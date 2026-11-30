use std::{
    mem::{size_of, zeroed},
    path::Path,
};
use windows_sys::Win32::{Foundation::*, Graphics::Gdi::*, UI::WindowsAndMessaging::*};
#[link(name = "user32")]
extern "system" {
    fn PrintWindow(window: HWND, dc: HDC, flags: u32) -> i32;
}
// Used only by --smoke-test. Capture this application's window, never the desktop.
pub unsafe fn save(window: HWND, path: &Path) {
    // Materialize the common controls off screen so Windows paints them even
    // when the smoke process was started with a hidden startup window.
    SetWindowPos(
        window,
        std::ptr::null_mut(),
        -16000,
        -16000,
        0,
        0,
        SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE,
    );
    ShowWindow(window, SW_SHOWNOACTIVATE);
    RedrawWindow(
        window,
        std::ptr::null(),
        std::ptr::null_mut(),
        RDW_INVALIDATE | RDW_UPDATENOW | RDW_ALLCHILDREN,
    );
    let mut r: RECT = zeroed();
    GetWindowRect(window, &mut r);
    let width = r.right - r.left;
    let height = r.bottom - r.top;
    if width <= 0 || height <= 0 || width > 8192 || height > 8192 {
        return;
    }
    let dc = GetDC(window);
    let memory = CreateCompatibleDC(dc);
    let bitmap = CreateCompatibleBitmap(dc, width, height);
    let old = SelectObject(memory, bitmap);
    PrintWindow(window, memory, 0);
    SelectObject(memory, old);
    let mut info: BITMAPINFO = zeroed();
    info.bmiHeader = BITMAPINFOHEADER {
        biSize: size_of::<BITMAPINFOHEADER>() as u32,
        biWidth: width,
        biHeight: height,
        biPlanes: 1,
        biBitCount: 32,
        biCompression: BI_RGB,
        ..zeroed()
    };
    let mut pixels = vec![0u8; (width * height * 4) as usize];
    let result = GetDIBits(
        memory,
        bitmap,
        0,
        height as u32,
        pixels.as_mut_ptr() as *mut _,
        &mut info,
        DIB_RGB_COLORS,
    );
    if result > 0 {
        let mut bytes = Vec::with_capacity(pixels.len() + 54);
        bytes.extend_from_slice(b"BM");
        bytes.extend_from_slice(&((pixels.len() + 54) as u32).to_le_bytes());
        bytes.extend_from_slice(&[0u8; 4]);
        bytes.extend_from_slice(&54u32.to_le_bytes());
        bytes.extend_from_slice(std::slice::from_raw_parts(
            &info.bmiHeader as *const _ as *const u8,
            40,
        ));
        bytes.extend_from_slice(&pixels);
        let _ = std::fs::write(path, bytes);
    }
    DeleteObject(bitmap);
    DeleteDC(memory);
    ReleaseDC(window, dc);
}
