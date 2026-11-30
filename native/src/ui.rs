//! Shared, device-independent layout and opaque native desktop colors.
use crate::rgb;
use std::mem::{size_of, zeroed};
use windows_sys::Win32::{
    Graphics::Gdi::*,
    UI::{Accessibility::*, WindowsAndMessaging::*},
};

pub const SIDEBAR: i32 = 240;
pub const THREAD_SIDEBAR: i32 = 304;
pub const SHELL_BREAKPOINT: i32 = 760;
pub const COMPANION_BREAKPOINT: i32 = 650;

/// Inspect the actual HWND rectangles; dropdown lists extend outside their field by design.
pub unsafe fn control_fits(
    parent: windows_sys::Win32::Foundation::HWND,
    child: windows_sys::Win32::Foundation::HWND,
    dropdown: bool,
) -> bool {
    use windows_sys::Win32::Foundation::{POINT, RECT};
    if child.is_null() || GetWindowLongPtrW(child, GWL_STYLE) as u32 & WS_VISIBLE == 0 {
        return true;
    }
    let mut client: RECT = zeroed();
    let mut bounds: RECT = zeroed();
    GetClientRect(parent, &mut client);
    GetWindowRect(child, &mut bounds);
    let mut tl = POINT {
        x: bounds.left,
        y: bounds.top,
    };
    let mut br = POINT {
        x: bounds.right,
        y: bounds.bottom,
    };
    ScreenToClient(parent, &mut tl);
    ScreenToClient(parent, &mut br);
    if dropdown {
        br.y = tl.y + 20;
    }
    tl.x >= 0
        && tl.y >= 0
        && br.x <= client.right
        && br.y <= client.bottom
        && br.x > tl.x
        && br.y > tl.y
}

#[link(name = "kernel32")]
extern "system" {
    fn FileTimeToSystemTime(
        file: *const windows_sys::Win32::Foundation::FILETIME,
        system: *mut windows_sys::Win32::Foundation::SYSTEMTIME,
    ) -> i32;
    fn SystemTimeToTzSpecificLocalTime(
        zone: *const std::ffi::c_void,
        utc: *const windows_sys::Win32::Foundation::SYSTEMTIME,
        local: *mut windows_sys::Win32::Foundation::SYSTEMTIME,
    ) -> i32;
}

/// Android provider timestamps are Unix milliseconds. No fabricated times for missing data.
pub fn timestamp(ms: i64) -> (String, String) {
    use windows_sys::Win32::Foundation::{FILETIME, SYSTEMTIME};
    if ms < 100_000_000_000 {
        return (String::new(), String::new());
    }
    let Some(ticks) = (ms as u64)
        .checked_mul(10_000)
        .and_then(|v| v.checked_add(116_444_736_000_000_000))
    else {
        return (String::new(), String::new());
    };
    unsafe {
        let file = FILETIME {
            dwLowDateTime: ticks as u32,
            dwHighDateTime: (ticks >> 32) as u32,
        };
        let mut utc: SYSTEMTIME = zeroed();
        let mut local: SYSTEMTIME = zeroed();
        if FileTimeToSystemTime(&file, &mut utc) == 0
            || SystemTimeToTzSpecificLocalTime(std::ptr::null(), &utc, &mut local) == 0
        {
            return (String::new(), String::new());
        }
        let month = [
            "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
        ]
        .get(local.wMonth.saturating_sub(1) as usize)
        .copied()
        .unwrap_or("");
        (
            format!("{} {month} {}", local.wDay, local.wYear),
            format!("{:02}:{:02}", local.wHour, local.wMinute),
        )
    }
}

#[derive(Clone, Copy)]
pub struct Palette {
    pub high_contrast: bool,
    pub background: u32,
    pub sidebar: u32,
    pub surface: u32,
    pub text: u32,
    pub secondary: u32,
    pub border: u32,
    pub accent: u32,
    pub selection: u32,
    pub selected_text: u32,
    pub outgoing: u32,
    pub outgoing_text: u32,
    pub incoming: u32,
}

impl Palette {
    pub fn new(dark: bool) -> Self {
        unsafe {
            let mut contrast: HIGHCONTRASTW = zeroed();
            contrast.cbSize = size_of::<HIGHCONTRASTW>() as u32;
            if SystemParametersInfoW(
                SPI_GETHIGHCONTRAST,
                contrast.cbSize,
                &mut contrast as *mut _ as *mut _,
                0,
            ) != 0
                && contrast.dwFlags & HCF_HIGHCONTRASTON != 0
            {
                let bg = GetSysColor(COLOR_WINDOW);
                let fg = GetSysColor(COLOR_WINDOWTEXT);
                let accent = GetSysColor(COLOR_HIGHLIGHT);
                let selected = GetSysColor(COLOR_HIGHLIGHTTEXT);
                return Self {
                    high_contrast: true,
                    background: bg,
                    sidebar: bg,
                    surface: bg,
                    text: fg,
                    secondary: fg,
                    border: fg,
                    accent,
                    selection: accent,
                    selected_text: selected,
                    outgoing: accent,
                    outgoing_text: selected,
                    incoming: GetSysColor(COLOR_BTNFACE),
                };
            }
        }
        if dark {
            Self {
                high_contrast: false,
                background: rgb(28, 29, 32),
                sidebar: rgb(36, 37, 41),
                surface: rgb(43, 44, 49),
                text: rgb(242, 243, 245),
                secondary: rgb(174, 177, 185),
                border: rgb(65, 67, 74),
                accent: rgb(117, 170, 255),
                selection: rgb(47, 68, 99),
                selected_text: rgb(200, 222, 255),
                outgoing: rgb(37, 112, 64),
                outgoing_text: rgb(255, 255, 255),
                incoming: rgb(52, 54, 60),
            }
        } else {
            Self {
                high_contrast: false,
                background: rgb(250, 250, 251),
                sidebar: rgb(241, 242, 245),
                surface: rgb(255, 255, 255),
                text: rgb(36, 38, 43),
                secondary: rgb(103, 108, 119),
                border: rgb(224, 226, 232),
                accent: rgb(32, 104, 206),
                selection: rgb(221, 234, 252),
                selected_text: rgb(21, 78, 157),
                outgoing: rgb(31, 126, 61),
                outgoing_text: rgb(255, 255, 255),
                incoming: rgb(233, 234, 238),
            }
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub struct CompanionLayout {
    pub width: i32,
    pub height: i32,
    pub compact: bool,
    pub list_visible: bool,
    pub detail_visible: bool,
    pub list_width: i32,
    pub content_x: i32,
    pub content_width: i32,
}

impl CompanionLayout {
    pub fn new(width: i32, height: i32, detail: bool) -> Self {
        let compact = width < COMPANION_BREAKPOINT;
        let list_width = if compact { width } else { THREAD_SIDEBAR };
        let content_x = if compact { 0 } else { list_width };
        Self {
            width,
            height,
            compact,
            list_visible: !compact || !detail,
            detail_visible: !compact || detail,
            list_width,
            content_x,
            content_width: width - content_x,
        }
    }
    pub fn list_top(self, phone: bool) -> i32 {
        if phone {
            158
        } else {
            108
        }
    }
    pub fn center(self) -> i32 {
        self.content_x + self.content_width / 2
    }
    pub fn keypad(self) -> (i32, i32, i32) {
        let size = ((self.height - 244) / 5)
            .clamp(36, 64)
            .min((self.content_width - 96) / 3);
        let gap = (size / 4).clamp(8, 16);
        let top = 136 + ((self.height - 244 - (size + gap) * 4) / 2).max(0);
        (size, gap, top)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn narrow_panes_are_exclusive_and_wide_panes_coexist() {
        for width in [360, 400, 520, 649, 650, 960, 1440] {
            for detail in [false, true] {
                let l = CompanionLayout::new(width, 480, detail);
                assert!(l.content_width > 0);
                assert_eq!(
                    l.list_visible && l.detail_visible,
                    width >= COMPANION_BREAKPOINT
                );
                assert_eq!(l.list_visible || l.detail_visible, true);
                let (size, gap, top) = l.keypad();
                assert!(size >= 36);
                assert!(3 * size + 2 * gap <= l.content_width - 32);
                assert!(top + 4 * (size + gap) <= l.height - 60);
            }
        }
    }
}
