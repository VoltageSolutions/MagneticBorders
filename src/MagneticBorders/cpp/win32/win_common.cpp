// visual_frame (DWM extended frame bounds) and the Grab And Move overlay helpers.
#include <dwmapi.h>

#include <array>
#include <string_view>

#include "win_common.hpp"

namespace mb::win32 {
namespace {
// The window classes of the overlays PowerToys Grab And Move shows during a drag: one for a move, two for a resize.
constexpr std::array<std::wstring_view, 3> kToolOverlayClasses{
    L"GrabAndMove_Overlay", L"GrabAndMove_ResizeFill", L"GrabAndMove_ResizeBorder"};

bool same(const RECT& a, const Rect& b) {
    return a.left == b.l && a.top == b.t && a.right == b.r && a.bottom == b.b;
}

struct TargetSearch {
    RECT overlay{};
    POINT cursor{};
    HWND match{};
    HWND under_cursor{};
};

BOOL CALLBACK find_target(HWND h, LPARAM lp) {
    auto& search = *reinterpret_cast<TargetSearch*>(lp);
    if (!IsWindowVisible(h) || IsIconic(h) || is_tool_overlay(h)) return TRUE;
    DWORD cloaked = 0;
    if (SUCCEEDED(DwmGetWindowAttribute(h, DWMWA_CLOAKED, &cloaked, sizeof(cloaked))) && cloaked)
        return TRUE;
    RECT rect{};
    if (!GetWindowRect(h, &rect)) return TRUE;
    const auto frame = visual_frame(h);
    const Rect window{rect.left, rect.top, rect.right, rect.bottom};
    if (same(search.overlay, window) || (frame && same(search.overlay, *frame))) {
        search.match = h;
        return FALSE;
    }
    if (!search.under_cursor && PtInRect(&rect, search.cursor)) search.under_cursor = h;
    return TRUE;
}
}  // namespace

std::optional<Rect> visual_frame(HWND hwnd) {
    RECT r{};
    if (FAILED(DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, &r, sizeof(r))))
        return std::nullopt;
    return Rect{r.left, r.top, r.right, r.bottom};
}

bool is_tool_overlay(HWND hwnd) {
    std::array<wchar_t, 64> name{};
    const int length = GetClassNameW(hwnd, name.data(), static_cast<int>(name.size()));
    if (length <= 0) return false;
    const std::wstring_view cls{name.data(), static_cast<std::size_t>(length)};
    return std::ranges::find(kToolOverlayClasses, cls) != kToolOverlayClasses.end();
}

HWND find_tool_target(HWND overlay, POINT cursor) {
    TargetSearch search;
    search.cursor = cursor;
    if (!GetWindowRect(overlay, &search.overlay)) return nullptr;
    EnumWindows(&find_target, reinterpret_cast<LPARAM>(&search));
    return search.match ? search.match : search.under_cursor;
}

}  // namespace mb::win32
