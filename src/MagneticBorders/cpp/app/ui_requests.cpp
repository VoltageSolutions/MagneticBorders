// UiRequests: the hand-off between pipe threads and the UI thread.
#include "ui_requests.hpp"

#include <utility>

namespace mb {

std::optional<UiRequest> UiRequests::ask(const std::string& line, const Post& post,
                                         std::chrono::milliseconds timeout) {
    {
        const std::scoped_lock lock(mu_);
        if (closed_) return std::nullopt;
    }
    auto request = std::make_shared<UiRequest>();
    request->line = line;
    if (!post(request)) return std::nullopt;
    std::unique_lock lock(mu_);
    // close() between the check above and this wait is seen by the predicate, so the wait ends at once.
    if (!cv_.wait_for(lock, timeout, [&] { return request->done || closed_; }) || !request->done)
        return std::nullopt;
    return *request;
}

void UiRequests::answer(UiRequest& request, std::string response, bool quit) {
    {
        const std::scoped_lock lock(mu_);
        request.response = std::move(response);
        request.quit = quit;
        request.done = true;
    }
    cv_.notify_all();
}

void UiRequests::close() {
    {
        const std::scoped_lock lock(mu_);
        closed_ = true;
    }
    cv_.notify_all();
}

}  // namespace mb
