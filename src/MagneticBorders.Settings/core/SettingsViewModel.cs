using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MagneticBorders.Settings.Core;

/// <summary>
/// The one view model behind both the flyout and the full window (CommunityToolkit.Mvvm source generators
/// produce the properties and commands). Changing a setting marks it dirty and schedules a save after the
/// debounce delay. The delay runs on a System.Threading.Timer, which posts the save to the UI thread, so FlushSave
/// reads the properties and ExcludedApps on the thread that changes them; it writes under a lock. Status polling and
/// engine commands are awaited with ConfigureAwait(true), so their continuations (and the property changes
/// that follow) run back on the UI thread. FlushSave posts the properties it changes to the synchronization
/// context the view model was created on. It never writes over a settings file it cannot read, and a failed
/// save stays pending and is tried again on each poll. No WinUI types, so it is unit-testable.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    /// <summary>Where settings.json is read and written.</summary>
    private readonly ISettingsStore _store;
    /// <summary>Pipe client used for status and quit.</summary>
    private readonly IEngineClient _engine;
    /// <summary>Windows' startup entry (UI-070).</summary>
    private readonly IStartupEntry _startup;
    /// <summary>True while StartAtLogin is set from the startup entry, so that change is not written back.</summary>
    private bool _readingStartup;
    /// <summary>One-shot debounce timer; posts FlushSave to the UI thread (runs it on the timer thread when there is no UI context, as in tests).</summary>
    private readonly Timer _saveTimer;
    /// <summary>How long QuitEngineAsync polls for the engine to stop answering, in milliseconds (2000 in the app).</summary>
    private readonly int _quitWaitMs;
    /// <summary>Debounce delay in milliseconds (300 in the app).</summary>
    private readonly int _debounceMs;
    /// <summary>Guards reload and save so they do not interleave.</summary>
    private readonly object _saveGate = new();
    /// <summary>Settings as last loaded or saved.</summary>
    private AppSettings _current = new();
    /// <summary>File write time at the last load or save, to spot edits made by someone else.</summary>
    private DateTime _loadedWriteUtc;
    /// <summary>True while ReloadFromDisk assigns properties, so those changes do not schedule a save.</summary>
    private bool _loading;
    /// <summary>True when there are unsaved changes.</summary>
    private bool _dirty;
    /// <summary>The UI thread's context, captured at construction; null in tests, where changes are raised directly.</summary>
    private readonly SynchronizationContext? _ui;
    /// <summary>The last custom Fine-tune values, restored by choosing Custom (UI-068), or null.</summary>
    private AttractionTuning? _custom;
    /// <summary>True while a style sets the Fine-tune values, so the values on the way are not remembered as custom.</summary>
    private bool _applyingStyle;
    /// <summary>True after Custom was chosen while the values still match a preset, so the list shows Custom.</summary>
    private bool _customChosen;

    /// <summary>
    /// Creates the view model, loads settings.json, and reads the startup entry. appVersion defaults to the entry
    /// assembly version. Without a startup entry, start at login is off and cannot be changed.
    /// </summary>
    public SettingsViewModel(ISettingsStore store, IEngineClient engine, int debounceMs = 300, string? appVersion = null, IStartupEntry? startup = null, int quitWaitMs = 2000)
    {
        _quitWaitMs = quitWaitMs;
        AppVersion = appVersion ?? AppInfo.FromEntryAssembly().Version;
        _store = store;
        _engine = engine;
        _startup = startup ?? new NoStartupEntry();
        _debounceMs = debounceMs;
        _ui = SynchronizationContext.Current;
        _saveTimer = new Timer(_ => SaveFromTimer(), null, Timeout.Infinite, Timeout.Infinite);
        ReloadFromDisk();
        ReadStartup();
    }

    /// <summary>True when start at login can be changed: the app is installed beside the settings app (UI-070).</summary>
    public bool StartupAvailable => _startup.Available;

    /// <summary>Why the startup entry could not be changed, or null. Generates StartupError.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StartupFailed))] private string? _startupError;

    /// <summary>True when the last change to the startup entry failed; opens its warning banner (UI-070).</summary>
    public bool StartupFailed => StartupError is not null;

    /// <summary>Sets StartAtLogin from the startup entry without writing it back.</summary>
    private void ReadStartup()
    {
        bool on;
        try { on = _startup.IsEnabled(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return; }
        _readingStartup = true;
        try { StartAtLogin = on; }
        finally { _readingStartup = false; }
    }

    /// <summary>Application version without build metadata.</summary>
    public string AppVersion { get; }

    /// <summary>Full path of settings.json, for the Open file button (UI-061).</summary>
    public string SettingsPath => _store.Path;

    /// <summary>Excluded executable names, bound to the list in the main window; changes made through AddApp and RemoveApp schedule a save.</summary>
    public ObservableCollection<string> ExcludedApps { get; } = new();

    /// <summary>Master switch. Generates Enabled; every setting property below saves after the debounce delay.</summary>
    [ObservableProperty] private bool _enabled;
    /// <summary>Start at login, as Windows' startup entry has it (UI-070). Generates StartAtLogin.</summary>
    [ObservableProperty] private bool _startAtLogin;
    /// <summary>Magnetic coupling on or off. Generates CouplingEnabled.</summary>
    [ObservableProperty] private bool _couplingEnabled;
    /// <summary>Coupling detection zone in pixels (double because it is bound to a Slider). Generates CouplingTolerance.</summary>
    [ObservableProperty] private double _couplingTolerance;
    /// <summary>Magnetic attraction on or off. Generates AttractionEnabled.</summary>
    [ObservableProperty] private bool _attractionEnabled;
    /// <summary>Pull-in distance in pixels (Slider-bound). Generates AttractionDistance.</summary>
    [ObservableProperty] private double _attractionDistance;
    /// <summary>Breakaway distance in pixels (Slider-bound). Generates AttractionBreakaway.</summary>
    [ObservableProperty] private double _attractionBreakaway;
    /// <summary>Snapping speed in pixels per second (Slider-bound). Generates AttractionMaxSpeed.</summary>
    [ObservableProperty] private double _attractionMaxSpeed;
    /// <summary>Snap to screen edges. Generates AttractionScreenEdges.</summary>
    [ObservableProperty] private bool _attractionScreenEdges;
    /// <summary>Snap to other windows. Generates AttractionWindows.</summary>
    [ObservableProperty] private bool _attractionWindows;
    /// <summary>Snap windows dropped by PowerToys Grab And Move. Generates AttractionGrabAndMove.</summary>
    [ObservableProperty] private bool _attractionGrabAndMove;
    /// <summary>Detailed logging in Magnetic Borders (logging.verbose). Generates LoggingVerbose.</summary>
    [ObservableProperty] private bool _loggingVerbose;
    /// <summary>Warn about apps running as administrator (warnings.elevated_apps, UI-071). Generates WarnElevatedApps.</summary>
    [ObservableProperty] private bool _warnElevatedApps;
    /// <summary>Whether the Fine-tune section of Magnetic attraction is open; not saved. Generates FineTuneExpanded.</summary>
    [ObservableProperty] private bool _fineTuneExpanded;
    /// <summary>What the last read of settings.json found. Generates FileState.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Editable), nameof(FileUnreadable), nameof(FileNewer), nameof(SaveProblem),
        nameof(FeaturesEnabled), nameof(CouplingZoneEnabled), nameof(AttractionZoneEnabled))]
    private SettingsFileState _fileState;
    /// <summary>Why settings.json cannot be read, or null. Generates FileError.</summary>
    [ObservableProperty] private string? _fileError;
    /// <summary>Why the last save failed, or null when it succeeded. Generates SaveError.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveFailed), nameof(SaveProblem))] private string? _saveError;
    /// <summary>Text in the "add excluded app" box. Generates NewApp; not persisted.</summary>
    [ObservableProperty] private string _newApp = "";

    /// <summary>Latest engine status, or null when no engine answered. Generates Status and raises change notifications for the text properties derived from it.</summary>
    [ObservableProperty] private EngineStatus? _status;
    /// <summary>Flyout background. Generates FlyoutBackdrop; FlyoutBackdropIndex mirrors it for a ComboBox.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FlyoutBackdropIndex))] private FlyoutBackdrop _flyoutBackdrop;

    /// <summary>True when the last poll got an answer from an engine.</summary>
    public bool EngineRunning => Status is not null;
    /// <summary>True when settings can be changed: the file is not unreadable (UI-060). Every setting control binds IsEnabled to this or to a property that includes it.</summary>
    public bool Editable => FileState != SettingsFileState.Unreadable;
    /// <summary>True while settings.json cannot be read; opens the error banner (UI-061).</summary>
    public bool FileUnreadable => FileState == SettingsFileState.Unreadable;
    /// <summary>True when settings.json comes from a newer version; opens the informational banner (UI-064).</summary>
    public bool FileNewer => FileState == SettingsFileState.Newer;
    /// <summary>True when the last save failed; opens the warning banner (UI-065).</summary>
    public bool SaveFailed => SaveError is not null;
    /// <summary>True when settings cannot be saved for either reason; shows the flyout's warning line (UI-066).</summary>
    public bool SaveProblem => FileUnreadable || SaveFailed;
    /// <summary>
    /// True when the master switch is on and settings can be changed. The coupling and attraction controls bind their
    /// IsEnabled to this, so everything but start at login, excluded apps, the flyout background, and
    /// troubleshooting greys out when Enabled is off.
    /// </summary>
    public bool FeaturesEnabled => Editable && Enabled;
    /// <summary>True when the coupling detection zone slider is usable: FeaturesEnabled and CouplingEnabled.</summary>
    public bool CouplingZoneEnabled => FeaturesEnabled && CouplingEnabled;
    /// <summary>True when the attraction sub-controls (edge and window toggles, distance and speed sliders) are usable: FeaturesEnabled and AttractionEnabled.</summary>
    public bool AttractionZoneEnabled => FeaturesEnabled && AttractionEnabled;

    /// <summary>
    /// The attraction style the Fine-tune values match (UI-067), as a ComboBox index: 0 Snap, 1 Stop at edges, 2 Custom.
    /// Setting a preset applies its values. Setting Custom restores the last custom values (UI-068), or keeps the current
    /// ones when there are none, and opens Fine-tune. Out-of-range values are ignored.
    /// </summary>
    public int AttractionStyleIndex
    {
        get => _customChosen ? (int)AttractionStyle.Custom : (int)AttractionPresets.Match(Tuning);
        set
        {
            if (value is >= 0 and <= 2 && value != AttractionStyleIndex) SelectStyle((AttractionStyle)value);
        }
    }

    /// <summary>The Fine-tune values as whole numbers, rounded as when saved.</summary>
    private AttractionTuning Tuning => new(Px(AttractionDistance), Px(AttractionBreakaway), Px(AttractionMaxSpeed));

    /// <summary>Sets the three Fine-tune values.</summary>
    private void SetTuning(AttractionTuning t)
    {
        AttractionDistance = t.DistancePx;
        AttractionBreakaway = t.BreakawayPx;
        AttractionMaxSpeed = t.MaxSpeed;
    }

    /// <summary>Applies a style: a preset's values, or the remembered custom ones.</summary>
    private void SelectStyle(AttractionStyle style)
    {
        if (!Editable) return;
        _applyingStyle = true;
        try
        {
            if (style == AttractionStyle.Custom)
            {
                if (_custom is AttractionTuning c) SetTuning(c);
                _customChosen = AttractionPresets.Match(Tuning) != AttractionStyle.Custom;
                FineTuneExpanded = true;
            }
            else
            {
                SetTuning(AttractionPresets.Values(style));
                _customChosen = false;
            }
        }
        finally { _applyingStyle = false; }
        OnPropertyChanged(nameof(AttractionStyleIndex));
    }

    /// <summary>
    /// Puts Magnetic attraction's settings back to their defaults: the Snap style and both target toggles on. The on/off
    /// switch and the remembered custom values stay (UI-069). Generates RestoreAttractionDefaultsCommand.
    /// </summary>
    [RelayCommand]
    public void RestoreAttractionDefaults()
    {
        if (!Editable) return;
        var d = new AppSettings();
        AttractionScreenEdges = d.AttractionScreenEdges;
        AttractionWindows = d.AttractionWindows;
        SelectStyle(AttractionStyle.Snap);
    }

    /// <summary>A slider value as whole pixels, rounded as when saved.</summary>
    private static int Px(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    /// <summary>After a Fine-tune value changed: remembers custom values (UI-068) and updates the style shown.</summary>
    private void TuningChanged()
    {
        if (!_applyingStyle)
        {
            _customChosen = false;
            var t = Tuning;
            if (!_loading && AttractionPresets.Match(t) == AttractionStyle.Custom) _custom = t;
        }
        OnPropertyChanged(nameof(AttractionStyleIndex));
        Touch();
    }

    /// <summary>ComboBox selection of FlyoutBackdrop: 0 translucent, 1 solid. Out-of-range values are ignored.</summary>
    public int FlyoutBackdropIndex
    {
        get => (int)FlyoutBackdrop;
        set { if (value is 0 or 1) FlyoutBackdrop = (FlyoutBackdrop)value; }
    }

    /// <summary>Keeps EngineRunning in step with Status.</summary>
    partial void OnStatusChanged(EngineStatus? value) => OnPropertyChanged(nameof(EngineRunning));

    /// <summary>Change hooks for the setting properties: these and the ones below them schedule a debounced save.</summary>
    partial void OnEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(FeaturesEnabled));
        OnPropertyChanged(nameof(CouplingZoneEnabled));
        OnPropertyChanged(nameof(AttractionZoneEnabled));
        Touch();
    }
    /// <summary>Writes the startup entry right away (UI-070). A refusal shows StartupError and the toggle goes back to what the entry holds.</summary>
    partial void OnStartAtLoginChanged(bool value)
    {
        if (_readingStartup) return;
        try
        {
            _startup.SetEnabled(value);
            StartupError = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StartupError = e.Message;
        }
        ReadStartup();
    }
    partial void OnCouplingEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(CouplingZoneEnabled));
        Touch();
    }
    partial void OnCouplingToleranceChanged(double value) => Touch();
    partial void OnAttractionEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(AttractionZoneEnabled));
        Touch();
    }
    partial void OnFlyoutBackdropChanged(FlyoutBackdrop value) => Touch();
    partial void OnAttractionDistanceChanged(double value) => TuningChanged();
    partial void OnAttractionBreakawayChanged(double value) => TuningChanged();
    partial void OnAttractionMaxSpeedChanged(double value) => TuningChanged();
    partial void OnAttractionScreenEdgesChanged(bool value) => Touch();
    partial void OnAttractionWindowsChanged(bool value) => Touch();
    partial void OnAttractionGrabAndMoveChanged(bool value) => Touch();
    partial void OnLoggingVerboseChanged(bool value) => Touch();
    partial void OnWarnElevatedAppsChanged(bool value) => Touch();

    /// <summary>Re-reads settings.json into the view model without scheduling a save.</summary>
    public void ReloadFromDisk()
    {
        lock (_saveGate)
        {
            _loading = true;
            try
            {
                var read = _store.Read();
                _current = read.Settings;
                _loadedWriteUtc = _store.LastWriteUtc;
                _custom = _current.AttractionCustom;
                _customChosen = false;
                FileState = read.State;
                FileError = read.Error;
                Enabled = _current.Enabled;
                CouplingEnabled = _current.CouplingEnabled;
                CouplingTolerance = _current.CouplingTolerancePx;
                AttractionEnabled = _current.AttractionEnabled;
                AttractionDistance = _current.AttractionDistancePx;
                AttractionBreakaway = _current.AttractionBreakawayPx;
                AttractionMaxSpeed = _current.AttractionMaxSpeed;
                // Values set to no preset by hand count as the remembered custom ones when nothing else was saved.
                var saved = new AttractionTuning(_current.AttractionDistancePx, _current.AttractionBreakawayPx, _current.AttractionMaxSpeed);
                if (_custom is null && AttractionPresets.Match(saved) == AttractionStyle.Custom) _custom = saved;
                AttractionScreenEdges = _current.AttractionScreenEdges;
                AttractionWindows = _current.AttractionWindows;
                AttractionGrabAndMove = _current.AttractionGrabAndMove;
                FlyoutBackdrop = _current.FlyoutBackdrop;
                LoggingVerbose = _current.LoggingVerbose;
                WarnElevatedApps = _current.WarnElevatedApps;
                ExcludedApps.Clear();
                foreach (var a in _current.ExcludedApps) ExcludedApps.Add(a);
            }
            finally { _loading = false; }
        }
    }

    /// <summary>Marks settings dirty and restarts the debounce timer; ignored while loading and while the file is unreadable (UI-060).</summary>
    private void Touch()
    {
        if (_loading || !Editable) return;
        _dirty = true;
        _saveTimer.Change(_debounceMs, Timeout.Infinite);
    }

    /// <summary>
    /// Writes pending changes now (also used by tests, by each poll after a failure, and on shutdown). Call it on the UI
    /// thread. A file that has become unreadable drops the change (UI-060); any other failure keeps it pending and sets
    /// SaveError (UI-065). Never throws.
    /// </summary>
    public void FlushSave()
    {
        lock (_saveGate)
        {
            if (!_dirty) return;
            var read = _store.Read();
            if (read.State == SettingsFileState.Unreadable)
            {
                _dirty = false;
                OnUi(() =>
                {
                    FileState = read.State;
                    FileError = read.Error;
                    SaveError = null;
                });
                return;
            }
            var s = read.Settings;
            s.Enabled = Enabled;
            s.CouplingEnabled = CouplingEnabled;
            s.CouplingTolerancePx = AppSettings.ClampZone((int)Math.Round(CouplingTolerance, MidpointRounding.AwayFromZero));
            s.AttractionEnabled = AttractionEnabled;
            s.AttractionDistancePx = AppSettings.ClampZone((int)Math.Round(AttractionDistance, MidpointRounding.AwayFromZero));
            s.AttractionBreakawayPx = AppSettings.ClampBreakaway((int)Math.Round(AttractionBreakaway, MidpointRounding.AwayFromZero));
            s.AttractionMaxSpeed = AppSettings.ClampSpeed((int)Math.Round(AttractionMaxSpeed, MidpointRounding.AwayFromZero));
            s.AttractionScreenEdges = AttractionScreenEdges;
            s.AttractionWindows = AttractionWindows;
            s.AttractionGrabAndMove = AttractionGrabAndMove;
            s.AttractionCustom = _custom;
            s.FlyoutBackdrop = FlyoutBackdrop;
            s.LoggingVerbose = LoggingVerbose;
            s.WarnElevatedApps = WarnElevatedApps;
            s.ExcludedApps = ExcludedApps.ToList();
            try
            {
                _store.Save(s);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The change stays pending; RefreshAsync tries again on the next poll.
                OnUi(() => SaveError = e.Message);
                return;
            }
            _dirty = false;
            _current = s;
            _loadedWriteUtc = _store.LastWriteUtc;
            OnUi(() =>
            {
                SaveError = null;
                FileState = read.State;
                FileError = null;
            });
        }
    }

    /// <summary>
    /// The debounce timer's callback. FlushSave reads the bound properties and ExcludedApps, which the UI thread
    /// changes, so it runs there: posted to the UI context, or directly when there is none.
    /// </summary>
    private void SaveFromTimer()
    {
        if (_ui is null) FlushSave();
        else _ui.Post(_ => FlushSave(), null);
    }

    /// <summary>Runs an action on the UI thread: directly when already there or when there is no UI context, otherwise posted.</summary>
    private void OnUi(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    /// <summary>
    /// Keeps a copy of the unreadable file as settings.json.bak and starts over with the defaults (UI-062). A failure
    /// sets SaveError. Generates ResetSettingsCommand.
    /// </summary>
    [RelayCommand]
    public void ResetSettings()
    {
        lock (_saveGate)
        {
            try
            {
                _store.ResetToDefaults();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SaveError = e.Message;
                return;
            }
            _dirty = false;
            SaveError = null;
        }
        ReloadFromDisk();
    }

    /// <summary>
    /// Polls the engine with "status" and stores the result in Status (null on failure). Before that it tries a
    /// failed save again (UI-065), or reloads settings.json when nothing is pending and the file is unreadable
    /// (UI-063) or someone else changed it. Generates RefreshCommand. Called by the 2 second poll in App and by
    /// the Refresh button.
    /// </summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (SaveFailed) FlushSave();
        if (!_dirty && (FileUnreadable || _store.LastWriteUtc != _loadedWriteUtc)) ReloadFromDisk();
        ReadStartup();  // the installer or another tool may have changed it
        var r = await _engine.SendAsync("status").ConfigureAwait(true);
        Status = r.Ok ? r.Status : null;
    }

    /// <summary>
    /// Sends "quit", then refreshes every 100 ms until the engine stops answering or the quit wait (2 s) runs out, so
    /// the status does not show Running for an engine that is on its way out. Generates QuitEngineCommand.
    /// </summary>
    [RelayCommand]
    public async Task QuitEngineAsync()
    {
        await _engine.SendAsync("quit").ConfigureAwait(true);
        var deadline = Environment.TickCount64 + _quitWaitMs;
        while (true)
        {
            await RefreshAsync().ConfigureAwait(true);
            if (Status is null || Environment.TickCount64 >= deadline) return;
            await Task.Delay(100).ConfigureAwait(true);
        }
    }

    /// <summary>Adds NewApp to ExcludedApps (appends ".exe" when there is no dot; skips case-insensitive duplicates) and clears the box. Generates AddAppCommand.</summary>
    [RelayCommand]
    public void AddApp()
    {
        var name = NewApp.Trim();
        if (name.Length == 0 || !Editable) return;
        if (!name.Contains('.')) name += ".exe";
        if (!ExcludedApps.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)))
        {
            ExcludedApps.Add(name);
            Touch();
        }
        NewApp = "";
    }

    /// <summary>Removes an exe name from ExcludedApps. Generates RemoveAppCommand.</summary>
    [RelayCommand]
    public void RemoveApp(string? name)
    {
        if (name is not null && Editable && ExcludedApps.Remove(name)) Touch();
    }

    /// <summary>Stops the timer and writes any pending change.</summary>
    public void Dispose()
    {
        _saveTimer.Dispose();
        FlushSave();
    }
}
