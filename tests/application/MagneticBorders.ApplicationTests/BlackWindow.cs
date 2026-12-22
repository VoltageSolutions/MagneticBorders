using System.Drawing;
using System.Windows.Forms;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// A plain black window on its own UI thread, so a screenshot shows whether another window lets it show through.
/// Not topmost, so the flyout opens above it. Closes on Dispose.
/// </summary>
internal sealed class BlackWindow : IDisposable
{
    private readonly Form _form;
    private readonly Thread _thread;

    private BlackWindow(Rectangle bounds)
    {
        using var ready = new ManualResetEventSlim();
        _form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            BackColor = Color.Black,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Bounds = bounds,
        };
        _form.Shown += (_, _) => ready.Set();
        _thread = new Thread(() => Application.Run(_form)) { IsBackground = true, Name = "MbBlackWindow" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(10))) { throw new TimeoutException("The black window did not show within 10 seconds."); }
    }

    /// <summary>Shows a black window over <paramref name="bounds"/>, in screen pixels.</summary>
    public static BlackWindow Show(Rectangle bounds) => new(bounds);

    public void Dispose()
    {
        _form.BeginInvoke(new Action(_form.Close));
        _thread.Join(TimeSpan.FromSeconds(5));
        _form.Dispose();
    }
}
