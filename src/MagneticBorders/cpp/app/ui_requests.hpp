// Hands pipe requests from pipe threads to the UI thread and waits for the answer.
#pragma once
#include <chrono>
#include <condition_variable>
#include <functional>
#include <memory>
#include <mutex>
#include <optional>
#include <string>

namespace mb {

/// One request on its way to the UI thread, and the answer once the UI thread has handled it.
struct UiRequest {
    /// The request line.
    std::string line;
    /// The response line, set by UiRequests::answer.
    std::string response;
    /// The request asked the engine to quit.
    bool quit{false};
    /// Set by UiRequests::answer.
    bool done{false};
};

/// Pipe threads call ask(), which posts a request to the UI thread and waits for answer() up to a timeout. Once the
/// UI thread stops handling requests it calls close(), and every waiting and later ask() returns at once. Thread-safe.
class UiRequests {
public:
    /// Hands the request to the UI thread; false when it cannot be handed over. Runs under the lock that close()
    /// takes, so it must not block or call back into UiRequests.
    using Post = std::function<bool(std::shared_ptr<UiRequest>)>;

    /// Posts `line` with `post` and waits up to `timeout` for answer(). The answered request, or nullopt when closed,
    /// when posting fails, or on timeout.
    [[nodiscard]] std::optional<UiRequest> ask(const std::string& line, const Post& post,
                                               std::chrono::milliseconds timeout);
    /// UI thread: stores the answer to a posted request and wakes its ask().
    void answer(UiRequest& request, std::string response, bool quit);
    /// UI thread, after its last message: ends every waiting ask() and refuses later ones. Once it returns, every
    /// request that will ever be posted has been posted, so the UI thread can free what is still queued.
    void close();

private:
    std::mutex mu_;
    std::condition_variable cv_;
    bool closed_{false};
};

}  // namespace mb
