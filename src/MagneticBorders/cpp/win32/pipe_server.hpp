// Named-pipe server and one-shot client for the engine's JSON-lines control protocol.
#pragma once
#include <atomic>
#include <functional>
#include <list>
#include <memory>
#include <mutex>
#include <optional>
#include <string>
#include <thread>

#include "win_common.hpp"

namespace mb::win32 {

/// The current user's SID as a string (S-1-5-21-...), or an empty string when it cannot be read.
[[nodiscard]] std::wstring current_user_sid();

/// Full name of the control pipe for this user and session: \\.\pipe\MagneticBorders-<user SID>-<session id>
/// (PIPE-001). One engine runs per session, like the instance lock.
[[nodiscard]] std::wstring pipe_name();

/// Named-pipe server (UTF-8, one JSON line per request and response). Runs on background threads: one accept thread
/// plus one thread per client, at most kMaxClients at a time. The handler is invoked on those threads and must be
/// thread-safe. The pipe is owned by the current user and only the current user may open it (PIPE-002). On
/// destruction it stops accepting, cancels the clients' pending I/O, and joins every thread, so no thread calls the
/// handler afterwards.
class PipeServer {
public:
    /// The reply to one request line.
    struct Reply {
        /// The response line, without the line break.
        std::string line;
        /// Called after the line was written and flushed to the client, or after writing failed (PIPE-014).
        std::function<void()> after;
    };
    /// Maps a request line to a reply.
    using Handler = std::function<Reply(const std::string& request_line)>;
    /// Reports a problem worth a log line, from a server thread.
    using Warn = std::function<void(const std::string& message)>;
    /// Most clients served at the same time; more wait for a free instance.
    static constexpr int kMaxClients = 4;

    /// Runs on the accept thread after its stop check and before it creates the next instance (not the first).
    /// Tests use it to hold the server in that moment; the engine passes none.
    using BetweenInstances = std::function<void()>;

    /// Starts the accept thread on `name` (pipe_name() by default).
    explicit PipeServer(Handler handler, Warn warn = {}, std::wstring name = pipe_name(),
                        BetweenInstances between_instances = {});
    /// Stops accepting, cancels the clients' I/O until they return, and joins every thread.
    ~PipeServer();
    PipeServer(const PipeServer&) = delete;
    PipeServer& operator=(const PipeServer&) = delete;

private:
    /// One connected client and its thread.
    struct Client {
        std::thread thread;
        std::atomic<bool> done{false};
    };
    /// Runs accept_loop_body, then sets accept_done_.
    void accept_loop();
    void accept_loop_body();
    /// Joins and removes clients that have finished; returns how many are still running.
    std::size_t reap();
    Handler handler_;
    Warn warn_;
    std::wstring name_;
    BetweenInstances between_instances_;
    std::atomic<bool> stopping_{false};
    /// Set when the accept thread has returned, so the destructor stops waking it.
    std::atomic<bool> accept_done_{false};
    std::mutex clients_mu_;
    std::list<std::unique_ptr<Client>> clients_;
    std::thread thread_;
};

/// Client: sends one request line to `name` and returns the response line (nullopt if no server or on timeout).
/// Any thread.
[[nodiscard]] std::optional<std::string> pipe_request(const std::string& request_line,
                                                      DWORD timeout_ms = 1000,
                                                      const std::wstring& name = pipe_name());

}  // namespace mb::win32
