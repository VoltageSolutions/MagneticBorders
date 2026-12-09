// UiRequests: the hand-off from pipe threads to the UI thread (PIPE-003).
#include <gtest/gtest.h>

#include <atomic>
#include <chrono>
#include <memory>
#include <mutex>
#include <thread>

#include "app/ui_requests.hpp"

using namespace mb;
using namespace std::chrono_literals;

namespace {
/// A stand-in UI thread queue that keeps the last posted request.
struct Inbox {
    std::mutex mu;
    std::shared_ptr<UiRequest> last;
    std::atomic<int> posts{0};
    UiRequests::Post post() {
        return [this](std::shared_ptr<UiRequest> r) {
            const std::scoped_lock lock(mu);
            last = std::move(r);
            ++posts;
            return true;
        };
    }
    std::shared_ptr<UiRequest> wait_for_post() {
        for (int i = 0; i < 1000; ++i) {
            {
                const std::scoped_lock lock(mu);
                if (last) return last;
            }
            std::this_thread::sleep_for(1ms);
        }
        return nullptr;
    }
};
}  // namespace

TEST(UiRequests, ReturnsTheUiThreadsAnswer) {
    UiRequests requests;
    Inbox inbox;
    std::thread ui([&] {
        const auto r = inbox.wait_for_post();
        ASSERT_TRUE(r);
        EXPECT_EQ(r->line, "status");
        requests.answer(*r, "ok", true);
    });
    const auto answered = requests.ask("status", inbox.post(), 10s);
    ui.join();
    ASSERT_TRUE(answered);
    EXPECT_EQ(answered->response, "ok");
    EXPECT_TRUE(answered->quit);
}

TEST(UiRequests, TimesOutWhenTheUiThreadDoesNotAnswer) {
    UiRequests requests;
    Inbox inbox;
    const auto start = std::chrono::steady_clock::now();
    EXPECT_FALSE(requests.ask("status", inbox.post(), 50ms));
    EXPECT_GE(std::chrono::steady_clock::now() - start, 50ms);
    EXPECT_EQ(inbox.posts.load(), 1);
}

TEST(UiRequests, CloseEndsAWaitingRequestAtOnce) {
    // The UI thread's message loop has ended: a pipe thread waiting for it must not wait out its timeout.
    UiRequests requests;
    Inbox inbox;
    std::thread ui([&] {
        ASSERT_TRUE(inbox.wait_for_post());
        requests.close();
    });
    const auto start = std::chrono::steady_clock::now();
    EXPECT_FALSE(requests.ask("status", inbox.post(), 10s));
    EXPECT_LT(std::chrono::steady_clock::now() - start, 2s);
    ui.join();
}

TEST(UiRequests, CloseWaitsForAPostInProgress) {
    // The engine frees the requests left in its queue right after close(). A post that is under way when close()
    // is called must land before close() returns, or that request is never freed.
    UiRequests requests;
    std::atomic<bool> posting{false};
    std::atomic<bool> posted{false};
    const UiRequests::Post slow_post = [&](const std::shared_ptr<UiRequest>&) {
        posting = true;
        std::this_thread::sleep_for(200ms);
        posted = true;
        return true;
    };
    std::thread pipe([&] { EXPECT_FALSE(requests.ask("status", slow_post, 10s)); });
    for (int i = 0; i < 1000 && !posting; ++i) std::this_thread::sleep_for(1ms);
    ASSERT_TRUE(posting.load());
    requests.close();
    EXPECT_TRUE(posted.load());
    pipe.join();
}

TEST(UiRequests, AfterCloseNothingIsPosted) {
    UiRequests requests;
    Inbox inbox;
    requests.close();
    EXPECT_FALSE(requests.ask("status", inbox.post(), 10s));
    EXPECT_EQ(inbox.posts.load(), 0);
}

TEST(UiRequests, AFailedPostAnswersAtOnce) {
    UiRequests requests;
    const auto start = std::chrono::steady_clock::now();
    EXPECT_FALSE(
        requests.ask("status", [](const std::shared_ptr<UiRequest>&) { return false; }, 10s));
    EXPECT_LT(std::chrono::steady_clock::now() - start, 2s);
}
