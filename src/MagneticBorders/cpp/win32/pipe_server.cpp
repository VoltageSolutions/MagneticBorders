// PipeServer accept loop, per-client line reader, the pipe name and security, and the pipe_request client.
#include "pipe_server.hpp"

#include <sddl.h>

#include <array>
#include <vector>

namespace mb::win32 {
namespace {

/// Reads into `pending` with `read` until it holds a whole line, then moves that line into `line`. False when the
/// read fails, the other end closes, or a line grows past 1 MiB.
template <typename Read>
bool read_line(std::string& pending, std::string& line, const Read& read) {
    for (;;) {
        if (const auto nl = pending.find('\n'); nl != std::string::npos) {
            line = pending.substr(0, nl);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            pending.erase(0, nl + 1);
            return true;
        }
        char buf[4096];
        DWORD got = 0;
        if (!read(buf, static_cast<DWORD>(sizeof(buf)), got) || got == 0) return false;
        pending.append(buf, got);
        if (pending.size() > (1u << 20)) return false;
    }
}

/// True once the stop event is set (or when there is no event to wait on).
bool stopped(HANDLE stop) { return WaitForSingleObject(stop, 0) != WAIT_TIMEOUT; }

/// One overlapped operation on a pipe: its OVERLAPPED and the manual-reset event that the operation signals.
class PendingIo {
public:
    PendingIo() : event_(CreateEventW(nullptr, TRUE, FALSE, nullptr)) { ov_.hEvent = event_.get(); }
    PendingIo(const PendingIo&) = delete;
    PendingIo& operator=(const PendingIo&) = delete;
    PendingIo(PendingIo&&) = delete;
    PendingIo& operator=(PendingIo&&) = delete;
    ~PendingIo() = default;

    /// False when the event could not be created; the operation must not start.
    [[nodiscard]] bool ready() const { return static_cast<bool>(event_); }
    [[nodiscard]] OVERLAPPED* get() { return &ov_; }

    /// Finishes an operation that has been started: `started` and `error` are its return value and GetLastError().
    /// A pending operation is waited for together with `stop`. When `stop` comes first, the operation is cancelled
    /// and the cancel is waited for, so the OVERLAPPED is free again. True when the operation succeeded.
    bool finish(HANDLE pipe, HANDLE stop, BOOL started, DWORD error, DWORD& bytes) {
        if (started) return GetOverlappedResult(pipe, &ov_, &bytes, FALSE) != FALSE;
        if (error != ERROR_IO_PENDING) return false;
        const std::array<HANDLE, 2> waits{event_.get(), stop};
        if (WaitForMultipleObjects(2, waits.data(), FALSE, INFINITE) == WAIT_OBJECT_0)
            return GetOverlappedResult(pipe, &ov_, &bytes, FALSE) != FALSE;
        CancelIoEx(pipe, &ov_);
        GetOverlappedResult(pipe, &ov_, &bytes, TRUE);
        return false;
    }

private:
    OVERLAPPED ov_{};
    UniqueHandle event_;
};

/// Reads from an overlapped pipe instance, giving up when `stop` is set.
bool read_some(HANDLE pipe, HANDLE stop, char* buf, DWORD size, DWORD& got) {
    PendingIo io;
    if (!io.ready()) return false;
    const BOOL started = ReadFile(pipe, buf, size, nullptr, io.get());
    const DWORD error = GetLastError();
    return io.finish(pipe, stop, started, error, got);
}

/// Writes all of `data` to an overlapped pipe instance, giving up when `stop` is set.
bool write_all(HANDLE pipe, HANDLE stop, const std::string& data) {
    PendingIo io;
    if (!io.ready()) return false;
    const BOOL started =
        WriteFile(pipe, data.data(), static_cast<DWORD>(data.size()), nullptr, io.get());
    const DWORD error = GetLastError();
    DWORD written = 0;
    return io.finish(pipe, stop, started, error, written) && written == data.size();
}

void serve_client(HANDLE pipe, HANDLE stop, const PipeServer::Handler& handler,
                  const std::function<void()>& before_flush) {
    const auto read = [&](char* buf, DWORD size, DWORD& got) {
        return read_some(pipe, stop, buf, size, got);
    };
    std::string pending, line;
    while (!stopped(stop) && read_line(pending, line, read)) {
        PipeServer::Reply reply = handler(line);
        reply.line.push_back('\n');
        const bool ok = write_all(pipe, stop, reply.line);
        // FlushFileBuffers has no overlapped form; the destructor cancels it when the client never reads.
        if (ok) {
            if (before_flush) before_flush();
            FlushFileBuffers(pipe);
        }
        // PIPE-014: the reply is written and flushed before the engine acts on it, so a quit needs no wait.
        if (reply.after) reply.after();
        if (!ok) break;
    }
    DisconnectNamedPipe(pipe);
}

/// Owns a security descriptor from ConvertStringSecurityDescriptorToSecurityDescriptorW.
struct LocalDescriptor {
    PSECURITY_DESCRIPTOR sd{};
    LocalDescriptor() = default;
    LocalDescriptor(const LocalDescriptor&) = delete;
    LocalDescriptor& operator=(const LocalDescriptor&) = delete;
    LocalDescriptor(LocalDescriptor&&) = delete;
    LocalDescriptor& operator=(LocalDescriptor&&) = delete;
    ~LocalDescriptor() {
        if (sd) LocalFree(sd);
    }
};

/// Owner and DACL of the pipe: owned by `sid` and open to `sid` only, the current user in the engine (PIPE-002).
/// The owner is set explicitly, because an elevated engine would otherwise make the Administrators group the owner,
/// and the settings app checks that the pipe's owner is its own user. False when `sid` is empty or not a SID.
bool user_only_descriptor(const std::wstring& sid, LocalDescriptor& out) {
    if (sid.empty()) return false;
    const std::wstring sddl = L"O:" + sid + L"D:P(A;;GA;;;" + sid + L")";
    return ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1,
                                                                &out.sd, nullptr) != FALSE;
}

}  // namespace

std::wstring current_user_sid() {
    HANDLE raw = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw)) return {};
    const UniqueHandle token{raw};
    DWORD size = 0;
    GetTokenInformation(token.get(), TokenUser, nullptr, 0, &size);
    if (size == 0) return {};
    std::vector<BYTE> buf(size);
    if (!GetTokenInformation(token.get(), TokenUser, buf.data(), size, &size)) return {};
    const auto* user = reinterpret_cast<const TOKEN_USER*>(buf.data());
    LPWSTR text = nullptr;
    if (!ConvertSidToStringSidW(user->User.Sid, &text)) return {};
    std::wstring sid{text};
    LocalFree(text);
    return sid;
}

std::wstring pipe_name() {
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    return L"\\\\.\\pipe\\MagneticBorders-" + current_user_sid() + L"-" + std::to_wstring(session);
}

PipeServer::PipeServer(Handler handler, Warn warn, std::wstring name, Hooks hooks)
    : handler_(std::move(handler)), warn_(std::move(warn)), name_(std::move(name)),
      hooks_(std::move(hooks)), stop_(CreateEventW(nullptr, TRUE, FALSE, nullptr)) {
    thread_ = std::thread([this] { accept_loop(); });
}

PipeServer::~PipeServer() {
    SetEvent(stop_.get());
    // The accept thread waits on the stop event in every wait, so it returns.
    if (thread_.joinable()) thread_.join();
    // The clients return at their next wait. Only a flush cannot wait on the event: cancelling the instance's I/O
    // ends it, and the cancel is repeated for a flush that starts after it. The handler itself returns within its
    // own timeout, so every wait here ends.
    while (reap() > 0) {
        {
            const std::scoped_lock lock(clients_mu_);
            for (const auto& c : clients_)
                if (!c->done) CancelIoEx(c->pipe.get(), nullptr);
        }
        Sleep(20);
    }
}

std::size_t PipeServer::reap() {
    const std::scoped_lock lock(clients_mu_);
    for (auto it = clients_.begin(); it != clients_.end();) {
        if ((*it)->done) {
            (*it)->thread.join();
            it = clients_.erase(it);
        } else {
            ++it;
        }
    }
    return clients_.size();
}

void PipeServer::accept_loop() {
    if (!stop_) {
        if (warn_) warn_("pipe: could not create the stop event; the control pipe is off");
        return;
    }
    const HANDLE stop = stop_.get();
    LocalDescriptor descriptor;
    const std::wstring sid = hooks_.user_sid ? hooks_.user_sid() : current_user_sid();
    if (!user_only_descriptor(sid, descriptor)) {
        // A pipe with the default DACL would be open to others (PIPE-002), and the settings app refuses it anyway.
        if (warn_)
            warn_(
                "pipe: could not build the user-only security descriptor; the control pipe is off");
        return;
    }
    SECURITY_ATTRIBUTES sa{static_cast<DWORD>(sizeof(SECURITY_ATTRIBUTES)), descriptor.sd, FALSE};
    bool first = true;
    bool warned = false;
    while (!stopped(stop)) {
        if (reap() >= static_cast<std::size_t>(kMaxClients)) {
            WaitForSingleObject(stop, 20);
            continue;
        }
        // A test can hold the thread here, after the stop check and before the next instance exists.
        if (!first && hooks_.between_instances) hooks_.between_instances();
        const HANDLE raw = CreateNamedPipeW(
            name_.c_str(),
            PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | (first ? FILE_FLAG_FIRST_PIPE_INSTANCE : 0),
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            PIPE_UNLIMITED_INSTANCES, 65536, 65536, 0, &sa);
        if (raw == INVALID_HANDLE_VALUE) {
            if (!warned && warn_) {
                warn_("pipe: could not create the control pipe (error " +
                      std::to_string(GetLastError()) + "); retrying");
            }
            warned = true;
            WaitForSingleObject(stop, 200);
            continue;
        }
        UniqueHandle pipe{raw};
        if (warned && warn_) warn_("pipe: created the control pipe");
        warned = false;
        first = false;
        PendingIo io;
        if (!io.ready()) {
            WaitForSingleObject(stop, 200);
            continue;
        }
        const BOOL started = ConnectNamedPipe(pipe.get(), io.get());
        const DWORD error = GetLastError();
        DWORD unused = 0;
        // ERROR_PIPE_CONNECTED: the client connected between CreateNamedPipeW and ConnectNamedPipe.
        const bool connected = (!started && error == ERROR_PIPE_CONNECTED) ||
                               io.finish(pipe.get(), stop, started, error, unused);
        if (!connected || stopped(stop)) continue;
        const std::scoped_lock lock(clients_mu_);
        auto client = std::make_unique<Client>();
        Client* c = client.get();
        c->pipe = std::move(pipe);
        c->thread = std::thread([this, c, stop] {
            serve_client(c->pipe.get(), stop, handler_, hooks_.before_flush);
            c->done = true;
        });
        clients_.push_back(std::move(client));
    }
}

std::optional<std::string> pipe_request(const std::string& request_line, DWORD timeout_ms,
                                        const std::wstring& name) {
    if (!WaitNamedPipeW(name.c_str(), timeout_ms)) return std::nullopt;
    UniqueHandle pipe{CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                  OPEN_EXISTING, 0, nullptr)};
    if (pipe.get() == INVALID_HANDLE_VALUE || !pipe) return std::nullopt;
    const std::string msg = request_line + "\n";
    DWORD n = 0;
    if (!WriteFile(pipe.get(), msg.data(), static_cast<DWORD>(msg.size()), &n, nullptr))
        return std::nullopt;
    std::string pending, line;
    const auto read = [&](char* buf, DWORD size, DWORD& got) {
        return ReadFile(pipe.get(), buf, size, &got, nullptr) != FALSE;
    };
    if (!read_line(pending, line, read)) return std::nullopt;
    return line;
}

}  // namespace mb::win32
