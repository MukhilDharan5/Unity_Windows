//! Bounded phone JPEG previews displayed in a native owned window.
use crate::wide;
use serde_json::Value;
use std::{
    ffi::c_void,
    mem::{transmute, zeroed},
    ptr::{null, null_mut},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::{Gdi::*, GdiPlus::*},
    Security::Cryptography::*,
    System::{Com::StructuredStorage::*, LibraryLoader::*, Memory::*},
    UI::WindowsAndMessaging::*,
};
const CLASS: &str = "Unity.Rust.PhotoPreview";
unsafe extern "system" fn procedure(hwnd: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    if msg == WM_NCCREATE {
        SetWindowLongPtrW(
            hwnd,
            GWLP_USERDATA,
            (*(l as *const CREATESTRUCTW)).lpCreateParams as isize,
        );
    }
    let bitmap = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as HBITMAP;
    match msg {
        WM_PAINT => {
            let mut ps: PAINTSTRUCT = zeroed();
            let dc = BeginPaint(hwnd, &mut ps);
            let mut r: RECT = zeroed();
            GetClientRect(hwnd, &mut r);
            FillRect(dc, &r, GetSysColorBrush(COLOR_WINDOW));
            if !bitmap.is_null() {
                let mut b: BITMAP = zeroed();
                GetObjectW(
                    bitmap,
                    std::mem::size_of::<BITMAP>() as i32,
                    &mut b as *mut _ as *mut c_void,
                );
                let mem = CreateCompatibleDC(dc);
                let old = SelectObject(mem, bitmap);
                let x = ((r.right - b.bmWidth) / 2).max(0);
                let y = ((r.bottom - b.bmHeight) / 2).max(0);
                BitBlt(dc, x, y, b.bmWidth, b.bmHeight, mem, 0, 0, SRCCOPY);
                SelectObject(mem, old);
                DeleteDC(mem);
            }
            EndPaint(hwnd, &ps);
            0
        }
        WM_DESTROY => {
            if !bitmap.is_null() {
                DeleteObject(bitmap);
            }
            0
        }
        _ => DefWindowProcW(hwnd, msg, w, l),
    }
}
unsafe fn decode(preview: &Value) -> Result<HBITMAP, String> {
    let encoded = preview["data"].as_str().ok_or("Preview data is missing")?;
    if preview["mime"] != "image/jpeg" || encoded.len() > 43692 {
        return Err("Invalid preview".into());
    }
    let encoded = wide(encoded);
    let mut size = 0u32;
    if CryptStringToBinaryW(
        encoded.as_ptr(),
        0,
        CRYPT_STRING_BASE64,
        null_mut(),
        &mut size,
        null_mut(),
        null_mut(),
    ) == 0
        || size == 0
        || size > 32768
    {
        return Err("Invalid preview encoding".into());
    }
    let memory = GlobalAlloc(GMEM_MOVEABLE, size as usize);
    if memory.is_null() {
        return Err("Could not allocate preview".into());
    }
    let data = GlobalLock(memory) as *mut u8;
    if data.is_null() {
        GlobalFree(memory);
        return Err("Could not load preview".into());
    }
    let decoded = CryptStringToBinaryW(
        encoded.as_ptr(),
        0,
        CRYPT_STRING_BASE64,
        data,
        &mut size,
        null_mut(),
        null_mut(),
    );
    GlobalUnlock(memory);
    if decoded == 0 {
        GlobalFree(memory);
        return Err("Invalid preview encoding".into());
    }
    let mut stream: *mut c_void = null_mut();
    if CreateStreamOnHGlobal(memory, 1, &mut stream) < 0 {
        GlobalFree(memory);
        return Err("Could not open preview".into());
    }
    let mut token = 0usize;
    let input = GdiplusStartupInput {
        GdiplusVersion: 1,
        DebugEventCallback: 0,
        SuppressBackgroundThread: 0,
        SuppressExternalCodecs: 1,
    };
    let mut result: Result<HBITMAP, String> = Err("Could not decode preview".into());
    if GdiplusStartup(&mut token, &input, null_mut()) == 0 {
        let mut image: *mut GpBitmap = null_mut();
        if GdipCreateBitmapFromStream(stream, &mut image) == 0 && !image.is_null() {
            let mut width = 0;
            let mut height = 0;
            let mut bitmap: HBITMAP = null_mut();
            if GdipGetImageWidth(image.cast(), &mut width) == 0
                && GdipGetImageHeight(image.cast(), &mut height) == 0
                && width > 0
                && height > 0
                && width <= 320
                && height <= 320
                && preview["width"].as_u64() == Some(width as u64)
                && preview["height"].as_u64() == Some(height as u64)
                && GdipCreateHBITMAPFromBitmap(image, &mut bitmap, 0xffffffff) == 0
                && !bitmap.is_null()
            {
                result = Result::Ok(bitmap);
            }
            GdipDisposeImage(image.cast());
        }
        GdiplusShutdown(token);
    }
    // IStream is a COM interface; release its owned HGLOBAL after decoding.
    let vtable = *(stream as *mut *mut *mut c_void);
    let release: unsafe extern "system" fn(*mut c_void) -> u32 = transmute(*vtable.add(2));
    release(stream);
    result
}
pub unsafe fn show(owner: HWND, preview: &Value) -> Result<(), String> {
    let bitmap = decode(preview)?;
    let instance = GetModuleHandleW(null());
    let class_name = wide(CLASS);
    let class = WNDCLASSEXW {
        cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
        lpfnWndProc: Some(procedure),
        hInstance: instance,
        hCursor: LoadCursorW(null_mut(), IDC_ARROW),
        lpszClassName: class_name.as_ptr(),
        ..zeroed()
    };
    RegisterClassExW(&class);
    let hwnd = CreateWindowExW(
        0,
        class_name.as_ptr(),
        wide("Unity · Photo preview").as_ptr(),
        WS_OVERLAPPEDWINDOW | WS_VISIBLE,
        CW_USEDEFAULT,
        CW_USEDEFAULT,
        440,
        440,
        owner,
        null_mut(),
        instance,
        bitmap,
    );
    if hwnd.is_null() {
        DeleteObject(bitmap);
        return Err("Could not open preview window".into());
    }
    Result::Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn valid_preview_and_mismatched_dimensions() {
        let mut preview = json!({"mime":"image/jpeg","width":8,"height":8,"data":include_str!("../tests/preview.base64")});
        let bitmap = unsafe { decode(&preview) }.expect("valid JPEG preview");
        unsafe {
            DeleteObject(bitmap);
        }
        preview["width"] = json!(9);
        assert!(unsafe { decode(&preview) }.is_err());
        preview["data"] = json!("not base64");
        assert!(unsafe { decode(&preview) }.is_err());
    }
}
