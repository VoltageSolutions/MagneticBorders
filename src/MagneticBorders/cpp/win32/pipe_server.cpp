// PipeServer accept loop, per-client line reader, the pipe name and security, and the pipe_request client.
#include "pipe_server.hpp"

#include <sddl.h>

#include <vector>

namespace mb::win32 {
namespace {

bool read_line(HANDLE pipe, std::string& pending, std::string& line) {
    for (;;) {
        if (const auto nl = pending.find('\n'); nl != std::string::npos) {
            line = pending.substr(0, nl);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            pending.erase(0, nl + 1);
            return true;
        }
        char buf[4096];
        DWORD got = 0;
        if (!ReadFile(pipe, buf, sizeof(buf), &got, nullptr) || got == 0) return false;
        pending.append(buf, got);
        if (pending.size() > (1u << 20)) return false;
    }
}

void serve_client(HANDLE raw, const PipeServer::Handler& handler,
                  const std::atomic<bool>& stopping) {
    UniqueHandle pipe{raw};
    std::string pending, line;
    while (!stopping && read_line(pipe.get(), pending, line)) {
        PipeServer::Reply reply = handler(line);
        reply.line.push_back('\n');
        DWORD written = 0;
        const bool ok =
            WriteFile(pipe.get(), reply.line.data(), static_cast<DWORD>(reply.line.size()),
                      &written, nullptr) != FALSE;
        if (ok) FlushFileBuffers(pipe.get());
        // PIPE-014: the reply is written and flushed before the engine acts on it, so a quit needs no wait.
        if (reply.after) reply.after();
        if (!ok) break;
    }
    DisconnectNamedPipe(pipe.get());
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

/// Owner and DACL of the pipe: owned by the current user and open to the current user only (PIPE-002). The owner is
/// set explicitly, because an elevated engine would otherwise make the Administrators group the owner, and the
/// settings app checks that the pipe's owner is its own user.
bool user_only_descriptor(LocalDescriptor& out) {
    const std::wstring sid = current_user_sid();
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

PipeServer::PipeServer(Handler handler, Warn warn, std::wstring name,
                       BetweenInstances between_instances)
    : handler_(std::move(handler)), warn_(std::move(warn)), name_(std::move(name)),
      between_instances_(std::move(between_instances)) {
    thread_ = std::thread([this] { accept_loop(); });
}

PipeServer::~PipeServer() {
    stopping_ = true;
    // Wake the accept thread until it returns. A throw-away client ends ConnectNamedPipe, and a cancel ends it too;
    // both can miss a thread that has checked stopping_ but not yet created the next instance, so they repeat
    // until the thread is done.
    while (!accept_done_) {
        const HANDLE h = CreateFileW(name_.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                     OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
        CancelSynchronousIo(thread_.native_handle());
        Sleep(5);
    }
    if (thread_.joinable()) thread_.join();
    // The clients may be blocked in a read, a write, or a flush. Cancel that I/O until each thread has seen
    // stopping_ and returned; a cancel can miss a thread that is between two calls, so it is repeated. The handler
    // itself returns within its own timeout, so every wait here ends.
    while (reap() > 0) {
        {
            const std::scoped_lock lock(clients_mu_);
            for (const auto& c : clients_)
                if (!c->done) CancelSynchronousIo(c->thread.native_handle());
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
    accept_loop_body();
    accept_done_ = true;
}

void PipeServer::accept_loop_body() {
    LocalDescriptor descriptor;
    const bool secured = user_only_descriptor(descriptor);
    if (!secured && warn_)
        warn_("pipe: could not build the user-only security descriptor; using the default");
    SECURITY_ATTRIBUTES sa{static_cast<DWORD>(sizeof(SECURITY_ATTRIBUTES)), descriptor.sd, FALSE};
    bool first = true;
    bool warned = false;
    while (!stopping_) {
        if (reap() >= static_cast<std::size_t>(kMaxClients)) {
            Sleep(20);
            continue;
        }
        // A test can hold the thread here, after the stop check and before the next instance exists.
        if (!first && between_instances_) between_instances_();
        const HANDLE pipe = CreateNamedPipeW(
            name_.c_str(), PIPE_ACCESS_DUPLEX | (first ? FILE_FLAG_FIRST_PIPE_INSTANCE : 0),
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            PIPE_UNLIMITED_INSTANCES, 65536, 65536, 0, secured ? &sa : nullptr);
        if (pipe == INVALID_HANDLE_VALUE) {
            if (stopping_) break;
            if (!warned && warn_) {
                warn_("pipe: could not create the control pipe (error " +
                      std::to_string(GetLastError()) + "); retrying");
            }
            warned = true;
            Sleep(200);
            continue;
        }
        if (warned && warn_) warn_("pipe: created the control pipe");
        warned = false;
        first = false;
        const BOOL ok = ConnectNamedPipe(pipe, nullptr) || GetLastError() == ERROR_PIPE_CONNECTED;
        if (!ok || stopping_) {
            CloseHandle(pipe);
            continue;
        }
        {
            const std::scoped_lock lock(clients_mu_);
            auto client = std::make_unique<Client>();
            Client* c = client.get();
            c->thread = std::thread([this, pipe, c] {
                serve_client(pipe, handler_, stopping_);
                c->done = true;
            });
            clients_.push_back(std::move(client));
        }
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
    if (!read_line(pipe.get(), pending, line)) return std::nullopt;
    return line;
}

}  // namespace mb::win32
