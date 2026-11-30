//! Dedicated Phone and Messages windows. All device operations use the existing host.
use crate::{
    engine::Reply,
    get_text, messages,
    pages::{entries, items, text},
    rgb, set_text, ui, wide,
};
use serde_json::{json, Value};
use std::{
    mem::{size_of, zeroed},
    ptr::{null, null_mut},
    sync::mpsc::Sender,
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::{Dwm::*, Gdi::*},
    System::LibraryLoader::*,
    UI::{Controls::*, HiDpi::*, Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};

const CLASS: &str = "Unity.Rust.Companion";
const SNAPSHOT: u32 = WM_APP + 60;
const REPLY: u32 = WM_APP + 61;
const THEME: u32 = WM_APP + 62;
const DO: u32 = WM_APP + 63;
pub const OPEN_MESSAGES: u32 = WM_APP + 64;
const COMPOSE: u32 = WM_APP + 65;
const LIST: usize = 15;
const BACK: usize = 16;
const LIST_OPTIONS: usize = 17;
const SEARCH_TIMER: usize = 70;
const DEVICE: usize = 10;
const SEARCH: usize = 11;
const RECIPIENT: usize = 12;
const COMPOSER: usize = 13;
const SIM: usize = 14;
const NEW: usize = 20;
const REFRESH: usize = 21;
const SEND: usize = 22;
const OPEN: usize = 23;
const SAVE: usize = 24;
const MORE: usize = 25;
const OPTIONS: usize = 26;
const SEARCH_NOW: usize = 27;
const RECENTS: usize = 30;
const CONTACTS: usize = 31;
const FAVORITES: usize = 32;
const KEYPAD: usize = 33;
const CALL: usize = 40;
const ANSWER: usize = 41;
const END: usize = 42;
const MUTE: usize = 43;
const HOLD: usize = 44;
const EDIT: usize = 45;
const MESSAGE: usize = 46;
const PIN: usize = 50;
const ARCHIVE: usize = 51;
const MUTED: usize = 52;
const DELETE: usize = 53;
const SHOW_ARCHIVED: usize = 54;
const RELOAD: usize = 55;
const FAVORITE: usize = 56;
const EARLIER: usize = 57;
#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Phone,
    Messages,
}
impl Kind {
    fn feature(self) -> &'static str {
        if self == Self::Phone {
            "call_control"
        } else {
            "sms"
        }
    }
    fn title(self) -> &'static str {
        if self == Self::Phone {
            "Unity Phone"
        } else {
            "Unity Messages"
        }
    }
    pub fn tag(self) -> u64 {
        if self == Self::Phone {
            1
        } else {
            2
        }
    }
}

struct Window {
    hwnd: HWND,
    kind: Kind,
    tx: Option<Sender<Value>>,
    demo: bool,
    dark: bool,
    dpi: u32,
    font: HFONT,
    bold: HFONT,
    small: HFONT,
    large: HFONT,
    avatar_font: HFONT,
    brush: HBRUSH,
    list: HWND,
    show_detail: bool,
    list_signature: String,
    device: HWND,
    search: HWND,
    recipient: HWND,
    composer: HWND,
    sim: HWND,
    buttons: Vec<(usize, HWND)>,
    snapshot: Value,
    device_id: String,
    stamp: String,
    ready: bool,
    rebuilding: bool,
    rows: Vec<Value>,
    selected: Value,
    history: Vec<Value>,
    accounts: Vec<Value>,
    cursor: Value,
    thread_cursor: Value,
    section: usize,
    archived: bool,
    view: u64,
    list_serial: u64,
    pending: usize,
    sending: bool,
    draft_version: Option<i64>,
    saved_body: String,
    restoring: bool,
    notice: String,
    scroll: i32,
    list_scroll: usize,
    state_signature: String,
    visual_signature: String,
    device_names: String,
}
impl Window {
    fn new(kind: Kind, tx: Option<Sender<Value>>, snapshot: Value, demo: bool, dark: bool) -> Self {
        Self {
            hwnd: null_mut(),
            kind,
            tx,
            demo,
            dark,
            dpi: 96,
            font: null_mut(),
            bold: null_mut(),
            small: null_mut(),
            large: null_mut(),
            avatar_font: null_mut(),
            brush: null_mut(),
            list: null_mut(),
            show_detail: false,
            list_signature: String::new(),
            device: null_mut(),
            search: null_mut(),
            recipient: null_mut(),
            composer: null_mut(),
            sim: null_mut(),
            buttons: vec![],
            snapshot,
            device_id: String::new(),
            stamp: String::new(),
            ready: false,
            rebuilding: false,
            rows: vec![],
            selected: Value::Null,
            history: vec![],
            accounts: vec![],
            cursor: Value::Null,
            thread_cursor: Value::Null,
            section: RECENTS,
            archived: false,
            view: 0,
            list_serial: 0,
            pending: 0,
            sending: false,
            draft_version: None,
            saved_body: String::new(),
            restoring: false,
            notice: String::new(),
            scroll: 0,
            list_scroll: 0,
            state_signature: String::new(),
            visual_signature: String::new(),
            device_names: String::new(),
        }
    }
    fn s(&self, n: i32) -> i32 {
        n * self.dpi as i32 / 96
    }
    fn palette(&self) -> ui::Palette {
        ui::Palette::new(self.dark || self.kind == Kind::Phone && !self.active_calls().is_empty())
    }
    fn bg(&self) -> u32 {
        self.palette().background
    }
    fn side(&self) -> u32 {
        self.palette().sidebar
    }
    fn fg(&self) -> u32 {
        self.palette().text
    }
    fn active_calls(&self) -> Vec<Value> {
        items(&self.feature_state()["phone_state"]["calls"])
            .into_iter()
            .filter(|c| c["state"] != 7)
            .collect()
    }
    unsafe fn geometry(&self) -> ui::CompanionLayout {
        let mut r: RECT = zeroed();
        GetClientRect(self.hwnd, &mut r);
        ui::CompanionLayout::new(
            r.right * 96 / self.dpi as i32,
            r.bottom * 96 / self.dpi as i32,
            self.show_detail || (self.kind == Kind::Phone && !self.active_calls().is_empty()),
        )
    }
    fn empty_hint(&self) -> String {
        if self.ready || self.demo {
            return "No results".into();
        }
        let device = self.dev();
        if items(&device["disabled"]).contains(&json!(self.kind.feature())) {
            return "Allow this feature in Unity’s settings.".into();
        }
        if !items(&device["links"]).is_empty() {
            if let Some(capability) = items(&device["capabilities"])
                .into_iter()
                .find(|c| c["id"] == self.kind.feature())
            {
                let reason = text(&capability, "reason");
                if !reason.is_empty() {
                    return reason;
                }
            }
            return format!(
                "Enable companion access in {} on Android.",
                self.kind.title()
            );
        }
        "Connect your phone in Unity".into()
    }
    fn filtered_rows(&self) -> Vec<&Value> {
        let query = get_text_safe(self.search).to_lowercase();
        self.rows
            .iter()
            .filter(|r| {
                query.is_empty()
                    || format!(
                        "{} {} {} {}",
                        display_name(r),
                        text(r, "number"),
                        text(r, "address"),
                        text(r, "preview")
                    )
                    .to_lowercase()
                    .contains(&query)
            })
            .collect()
    }
    fn dev(&self) -> Value {
        items(&self.snapshot["devices"])
            .into_iter()
            .find(|d| text(d, "id") == self.device_id)
            .unwrap_or(Value::Null)
    }
    fn feature_state(&self) -> Value {
        self.dev()["state"][self.kind.feature()].clone()
    }
    fn dirty(&self) -> bool {
        self.kind == Kind::Messages && get_text_safe(self.composer) != self.saved_body
    }
    unsafe fn control(&self, class: &str, label: &str, id: usize, style: u32) -> HWND {
        let h = CreateWindowExW(
            0,
            wide(class).as_ptr(),
            wide(label).as_ptr(),
            WS_CHILD | WS_VISIBLE | style,
            0,
            0,
            1,
            1,
            self.hwnd,
            id as HMENU,
            GetModuleHandleW(null()),
            null(),
        );
        SendMessageW(h, WM_SETFONT, self.font as usize, 1);
        h
    }
    unsafe fn button(&mut self, id: usize, label: &str) {
        let h = self.control("BUTTON", label, id, WS_TABSTOP | BS_OWNERDRAW as u32);
        self.buttons.push((id, h));
    }
    unsafe fn fonts(&mut self) {
        for f in [
            self.font,
            self.bold,
            self.small,
            self.large,
            self.avatar_font,
        ] {
            if !f.is_null() {
                DeleteObject(f);
            }
        }
        let dpi = self.dpi as i32;
        let make = |height: i32, weight: i32| {
            CreateFontW(
                -height * dpi / 96,
                0,
                0,
                0,
                weight,
                0,
                0,
                0,
                DEFAULT_CHARSET as u32,
                0,
                0,
                CLEARTYPE_QUALITY as u32,
                0,
                wide("Segoe UI").as_ptr(),
            )
        };
        self.font = make(14, 400);
        self.bold = make(14, 600);
        self.small = make(12, 400);
        self.large = make(26, 600);
        self.avatar_font = make(34, 500);
    }
    unsafe fn create(&mut self) {
        self.dpi = GetDpiForWindow(self.hwnd).max(96);
        self.fonts();
        self.brush = CreateSolidBrush(self.bg());
        self.list = self.control(
            "LISTBOX",
            if self.kind == Kind::Messages {
                "Conversations"
            } else {
                "Contacts and recent calls"
            },
            LIST,
            WS_TABSTOP
                | WS_VSCROLL
                | LBS_NOTIFY as u32
                | LBS_OWNERDRAWFIXED as u32
                | LBS_HASSTRINGS as u32
                | LBS_NOINTEGRALHEIGHT as u32,
        );
        SendMessageW(
            self.list,
            LB_SETITEMHEIGHT,
            0,
            self.s(if self.kind == Kind::Messages { 80 } else { 72 }) as isize,
        );
        self.button(BACK, "‹ Back");
        self.button(LIST_OPTIONS, "List actions");
        self.device = self.control(
            "COMBOBOX",
            "Phone",
            DEVICE,
            WS_TABSTOP | CBS_DROPDOWNLIST as u32 | WS_VSCROLL,
        );
        self.search = self.control("EDIT", "", SEARCH, WS_TABSTOP | ES_AUTOHSCROLL as u32);
        SendMessageW(
            self.search,
            EM_SETCUEBANNER,
            0,
            wide(if self.kind == Kind::Messages {
                "Search messages"
            } else {
                "Search contacts or calls"
            })
            .as_ptr() as isize,
        );
        self.recipient = self.control(
            "EDIT",
            "",
            RECIPIENT,
            WS_TABSTOP
                | ES_AUTOHSCROLL as u32
                | if self.kind == Kind::Phone {
                    ES_CENTER as u32
                } else {
                    0
                },
        );
        SendMessageW(
            self.recipient,
            EM_SETCUEBANNER,
            0,
            wide(if self.kind == Kind::Messages {
                "Phone number"
            } else {
                "Enter a phone number"
            })
            .as_ptr() as isize,
        );
        self.composer = self.control(
            "EDIT",
            "",
            COMPOSER,
            WS_TABSTOP
                | ES_MULTILINE as u32
                | ES_AUTOVSCROLL as u32
                | ES_WANTRETURN as u32
                | WS_VSCROLL,
        );
        SendMessageW(self.composer, EM_SETLIMITTEXT, 4096, 0);
        SendMessageW(
            self.composer,
            EM_SETCUEBANNER,
            0,
            wide("Text message").as_ptr() as isize,
        );
        self.sim = self.control(
            "COMBOBOX",
            "SIM",
            SIM,
            WS_TABSTOP | CBS_DROPDOWNLIST as u32 | WS_VSCROLL,
        );
        self.button(
            NEW,
            if self.kind == Kind::Messages {
                "New message"
            } else {
                "Keypad"
            },
        );
        self.button(REFRESH, "Refresh");
        self.button(SEARCH_NOW, "Search");
        self.button(OPTIONS, "Conversation actions");
        self.button(MORE, "Load more");
        if self.kind == Kind::Messages {
            self.button(OPEN, "Open recipient");
            self.button(SEND, "Send SMS");
            self.button(SAVE, "Save draft");
            self.button(RELOAD, "Reload draft");
        } else {
            for (id, label) in [
                (RECENTS, "Recents"),
                (CONTACTS, "Contacts"),
                (FAVORITES, "Favorites"),
                (KEYPAD, "Keypad"),
                (CALL, "Call"),
                (ANSWER, "Answer"),
                (END, "End call"),
                (MUTE, "Mute"),
                (HOLD, "Hold / resume"),
                (EDIT, "Edit on phone"),
                (MESSAGE, "Message"),
            ] {
                self.button(id, label);
            }
            for (i, digit) in "123456789*0#".chars().enumerate() {
                self.button(100 + i, &digit.to_string());
            }
        }
        self.theme(self.dark);
        self.sync(self.snapshot.clone());
        if self.demo {
            self.demo_data();
        }
        self.layout();
    }
    unsafe fn theme(&mut self, dark: bool) {
        self.dark = dark;
        if !self.brush.is_null() {
            DeleteObject(self.brush);
        }
        self.brush = CreateSolidBrush(self.bg());
        let value = dark as i32;
        DwmSetWindowAttribute(
            self.hwnd,
            DWMWA_USE_IMMERSIVE_DARK_MODE as u32,
            &value as *const _ as *const _,
            4,
        );
        for h in [
            self.list,
            self.search,
            self.recipient,
            self.composer,
            self.device,
            self.sim,
        ] {
            SetWindowTheme(
                h,
                wide(if dark {
                    "DarkMode_Explorer"
                } else {
                    "Explorer"
                })
                .as_ptr(),
                null(),
            );
        }
        InvalidateRect(self.hwnd, null(), 1);
    }
    unsafe fn put(&self, h: HWND, x: i32, y: i32, w: i32, height: i32) {
        MoveWindow(
            h,
            self.s(x),
            self.s(y),
            self.s(w.max(1)),
            self.s(height.max(1)),
            1,
        );
    }
    fn button_handle(&self, id: usize) -> HWND {
        self.buttons
            .iter()
            .find(|(i, _)| *i == id)
            .map(|(_, h)| *h)
            .unwrap_or(null_mut())
    }
    unsafe fn place_button(&self, id: usize, x: i32, y: i32, w: i32, h: i32) {
        let b = self.button_handle(id);
        if !b.is_null() {
            self.put(b, x, y, w, h);
        }
    }
    unsafe fn show_button(&self, id: usize, show: bool) {
        let h = self.button_handle(id);
        if !h.is_null() {
            ShowWindow(h, if show { SW_SHOW } else { SW_HIDE });
        }
    }
    unsafe fn update_list(&mut self) {
        let rows: Vec<Value> = self.filtered_rows().into_iter().cloned().collect();
        let signature = serde_json::to_string(&rows).unwrap_or_default();
        if signature != self.list_signature {
            self.list_signature = signature;
            let top = SendMessageW(self.list, LB_GETTOPINDEX, 0, 0).max(0);
            self.rebuilding = true;
            SendMessageW(self.list, WM_SETREDRAW, 0, 0);
            SendMessageW(self.list, LB_RESETCONTENT, 0, 0);
            for row in &rows {
                let name = display_name(row);
                let label = format!("{} {} {}", name, text(row, "number"), text(row, "preview"));
                SendMessageW(self.list, LB_ADDSTRING, 0, wide(&label).as_ptr() as isize);
            }
            SendMessageW(self.list, LB_SETTOPINDEX, top as usize, 0);
            SendMessageW(self.list, WM_SETREDRAW, 1, 0);
            self.rebuilding = false;
            InvalidateRect(self.list, null(), 0);
        }
        let selected = rows
            .iter()
            .position(|r| !self.selected.is_null() && r["id"] == self.selected["id"])
            .map(|n| n as isize)
            .unwrap_or(-1);
        // Back keeps the open thread in memory. Clear only the native highlight
        // so clicking that same row generates a selection notification again.
        let selected = if self.geometry().compact && !self.show_detail {
            -1
        } else {
            selected
        };
        if SendMessageW(self.list, LB_GETCURSEL, 0, 0) != selected {
            self.rebuilding = true;
            SendMessageW(self.list, LB_SETCURSEL, selected as usize, 0);
            self.rebuilding = false;
        }
    }
    unsafe fn layout(&mut self) {
        if self.device.is_null() {
            return;
        }
        self.update_list();
        let l = self.geometry();
        let (w, h, side, x, cw) = (
            l.width,
            l.height,
            l.list_width,
            l.content_x,
            l.content_width,
        );
        let list_top = l.list_top(self.kind == Kind::Phone);
        self.put(self.search, 26, 72, side - 88, 24);
        self.place_button(LIST_OPTIONS, side - 52, 66, 36, 32);
        self.show_button(LIST_OPTIONS, l.list_visible);
        self.place_button(SEARCH_NOW, side - 78, 66, 62, 32);
        self.place_button(NEW, side - 121, 14, 105, 32);
        self.put(
            self.list,
            8,
            list_top,
            side - 16,
            (h - list_top - 84).max(32),
        );
        self.put(self.device, 16, h - 60, side - 32, 230);
        self.place_button(REFRESH, 16, h - 104, 88, 30);
        self.place_button(MORE, side - 116, h - 104, 100, 30);
        for control in [self.list, self.search, self.device] {
            ShowWindow(control, if l.list_visible { SW_SHOW } else { SW_HIDE });
        }
        self.show_button(NEW, l.list_visible);
        for id in [SEARCH_NOW, REFRESH, MORE] {
            self.show_button(id, false);
        }
        self.place_button(BACK, x + 12, 16, 66, 32);
        self.show_button(BACK, l.compact && l.detail_visible);
        self.place_button(OPTIONS, w - 58, 16, 40, 32);
        self.show_button(OPTIONS, l.detail_visible);
        if self.kind == Kind::Messages {
            let composing = self.selected.is_null();
            self.put(self.recipient, x + 48, 91, cw - 188, 28);
            self.place_button(OPEN, w - 132, 86, 112, 34);
            ShowWindow(
                self.recipient,
                if l.detail_visible && composing {
                    SW_SHOW
                } else {
                    SW_HIDE
                },
            );
            self.show_button(OPEN, l.detail_visible && composing);
            let editor_h =
                (SendMessageW(self.composer, EM_GETLINECOUNT, 0, 0).clamp(1, 4) as i32 * 20 + 20)
                    .clamp(44, 100);
            let editor_y = h - editor_h - if self.accounts.len() > 1 { 48 } else { 20 };
            self.put(
                self.composer,
                x + 28,
                editor_y + 10,
                cw - 104,
                editor_h - 16,
            );
            self.place_button(SEND, w - 62, editor_y + (editor_h - 34) / 2, 34, 34);
            self.put(self.sim, x + 20, h - 34, 150, 180);
            self.place_button(SAVE, w - 232, h - 38, 98, 30);
            self.place_button(RELOAD, w - 128, h - 38, 108, 30);
            ShowWindow(
                self.composer,
                if l.detail_visible { SW_SHOW } else { SW_HIDE },
            );
            ShowWindow(
                self.sim,
                if l.detail_visible && self.accounts.len() > 1 {
                    SW_SHOW
                } else {
                    SW_HIDE
                },
            );
            self.show_button(SEND, l.detail_visible);
            for id in [SAVE, RELOAD] {
                self.show_button(id, false);
            }
        } else {
            for (i, id) in [RECENTS, CONTACTS, FAVORITES, KEYPAD].iter().enumerate() {
                let bw = (side - 24) / 4;
                self.place_button(*id, 12 + i as i32 * bw, 112, bw, 34);
                self.show_button(*id, l.list_visible);
            }
            let center = l.center();
            let calls = self.active_calls();
            let active = !calls.is_empty();
            let keypad = self.section == KEYPAD && !active;
            self.put(
                self.recipient,
                x + 24,
                if keypad {
                    90
                } else {
                    if h < 600 {
                        238
                    } else {
                        292
                    }
                },
                cw - 48,
                38,
            );
            ShowWindow(
                self.recipient,
                if l.detail_visible && !active && (keypad || !self.selected.is_null()) {
                    SW_SHOW
                } else {
                    SW_HIDE
                },
            );
            self.put(self.sim, center - 90, h - 60, 180, 180);
            ShowWindow(
                self.sim,
                if l.detail_visible && !active && self.accounts.len() > 1 {
                    SW_SHOW
                } else {
                    SW_HIDE
                },
            );
            let (size, gap, top) = l.keypad();
            for i in 0..12 {
                self.place_button(
                    100 + i,
                    center - (size * 3 + gap * 2) / 2 + (i as i32 % 3) * (size + gap),
                    top + (i as i32 / 3) * (size + gap),
                    size,
                    size,
                );
                self.show_button(100 + i, l.detail_visible && keypad);
            }
            let call_y = if keypad {
                (top + 4 * (size + gap) + 8).min(h - 116)
            } else {
                if h < 600 {
                    292
                } else {
                    350
                }
            };
            self.place_button(CALL, center - 68, call_y, 136, 44);
            let message = !keypad && !self.selected.is_null();
            if message {
                self.place_button(CALL, center - 114, call_y, 108, 44);
                self.place_button(MESSAGE, center + 6, call_y, 108, 44);
            }
            self.place_button(EDIT, center - 80, call_y + 56, 160, 34);
            self.show_button(
                EDIT,
                l.detail_visible
                    && !active
                    && matches!(self.section, CONTACTS | FAVORITES)
                    && !self.selected.is_null(),
            );
            self.show_button(MESSAGE, l.detail_visible && message && !active);
            self.show_button(
                CALL,
                l.detail_visible && !active && (keypad || !self.selected.is_null()),
            );
            let control_y = (h - 204).max(260);
            self.place_button(MUTE, center - 110, control_y, 102, 48);
            self.place_button(HOLD, center + 8, control_y, 102, 48);
            self.place_button(ANSWER, center - 110, h - 112, 102, 48);
            self.place_button(END, center + 8, h - 112, 102, 48);
            for id in [ANSWER, END, MUTE, HOLD] {
                self.show_button(id, l.detail_visible && active);
            }
            let can_answer = calls.iter().any(|c| c["canAnswer"] == true);
            self.show_button(ANSWER, l.detail_visible && active && can_answer);
            if !can_answer {
                self.place_button(END, center - 68, h - 112, 136, 48);
            }
            set_text(
                self.button_handle(HOLD),
                if calls.iter().any(|c| c["canResume"] == true) {
                    "Resume"
                } else {
                    "Hold"
                },
            );
            set_text(
                self.button_handle(MUTE),
                if self.feature_state()["phone_state"]["muted"] == true {
                    "Unmute"
                } else {
                    "Mute"
                },
            );
            ShowWindow(self.composer, SW_HIDE);
        }
        self.show_button(
            BACK,
            l.compact && l.detail_visible && self.active_calls().is_empty(),
        );
        self.enable();
        InvalidateRect(self.hwnd, null(), 0);
    }

    unsafe fn enable(&self) {
        for (id, h) in &self.buttons {
            let local = matches!(
                *id,
                NEW | OPTIONS | RECENTS | CONTACTS | FAVORITES | KEYPAD | SEARCH_NOW
            ) || *id >= 100;
            EnableWindow(
                *h,
                (local || (!self.demo && self.ready && !self.sending)) as i32,
            );
        }
        EnableWindow(self.device, (!self.sending) as i32);
        EnableWindow(self.recipient, (!self.sending) as i32);
        EnableWindow(self.composer, (!self.sending) as i32);
        EnableWindow(self.sim, (!self.sending) as i32);
        if self.kind == Kind::Phone {
            let calls = self.active_calls();
            for (id, allowed) in [
                (ANSWER, calls.iter().any(|c| c["canAnswer"] == true)),
                (END, calls.iter().any(|c| c["canEnd"] == true)),
                (
                    HOLD,
                    calls
                        .iter()
                        .any(|c| c["canHold"] == true || c["canResume"] == true),
                ),
            ] {
                EnableWindow(
                    self.button_handle(id),
                    (!self.demo && self.ready && allowed) as i32,
                );
            }
        }
    }
    unsafe fn sync(&mut self, snapshot: Value) {
        self.snapshot = snapshot;
        let devices = items(&self.snapshot["devices"]);
        // Polls include unrelated media/telemetry. Keep the latest transport
        // tokens, but touch controls only when this window's view changes.
        let signature = devices
            .iter()
            .map(|d| {
                json!([
                    d["id"],
                    d["name"],
                    crate::pages::view_generation(d),
                    is_ready(d, self.kind),
                    d["state"][self.kind.feature()],
                    d["disabled"],
                    d["capabilities"]
                ])
            })
            .collect::<Vec<_>>();
        let signature = json!([signature, self.device_id]).to_string();
        if self.visual_signature == signature && !self.stamp.is_empty() {
            return;
        }
        self.visual_signature = signature;
        let previous = self.device_id.clone();
        if !devices.iter().any(|d| text(d, "id") == self.device_id) {
            self.device_id = devices.first().map(|d| text(d, "id")).unwrap_or_default();
        }
        let names = devices
            .iter()
            .map(|d| json!([d["id"], d["name"]]))
            .collect::<Vec<_>>();
        let names = json!(names).to_string();
        self.rebuilding = true;
        if names != self.device_names {
            self.device_names = names;
            SendMessageW(self.device, WM_SETREDRAW, 0, 0);
            SendMessageW(self.device, CB_RESETCONTENT, 0, 0);
            if devices.is_empty() {
                SendMessageW(
                    self.device,
                    CB_ADDSTRING,
                    0,
                    wide("No phone paired").as_ptr() as isize,
                );
            }
            for d in &devices {
                SendMessageW(
                    self.device,
                    CB_ADDSTRING,
                    0,
                    wide(&text(d, "name")).as_ptr() as isize,
                );
            }
            SendMessageW(self.device, WM_SETREDRAW, 1, 0);
            InvalidateRect(self.device, null(), 0);
        }
        let idx = devices
            .iter()
            .position(|d| text(d, "id") == self.device_id)
            .unwrap_or(0);
        if SendMessageW(self.device, CB_GETCURSEL, 0, 0) != idx as isize {
            SendMessageW(self.device, CB_SETCURSEL, idx, 0);
        }
        self.rebuilding = false;
        let d = self.dev();
        self.ready = is_ready(&d, self.kind);
        let stamp = format!(
            "{}|{}|{}|{}",
            self.device_id,
            crate::pages::view_generation(&d),
            self.ready,
            if self.kind == Kind::Messages {
                text(&d["state"]["sms"]["messages_state"], "epoch")
            } else {
                String::new()
            }
        );
        if self.stamp != stamp {
            let keep_local_text = self.dirty() || self.sending;
            if !keep_local_text {
                set_text(self.composer, "");
                set_text(self.recipient, "");
            }
            self.sending = false;
            self.pending = 0;
            self.stamp = stamp;
            self.view += 1;
            self.rows.clear();
            self.history.clear();
            self.selected = Value::Null;
            self.draft_version = None;
            self.saved_body = String::new();
            self.cursor = Value::Null;
            self.thread_cursor = Value::Null;
            if previous != self.device_id {
                set_text(self.recipient, "");
            }
            self.list_scroll = 0;
            self.state_signature.clear();
            if self.ready && !self.demo {
                self.load_list(false);
                self.rpc(
                    if self.kind == Kind::Messages {
                        "listSubscriptions"
                    } else {
                        "getSimAccounts"
                    },
                    json!({}),
                    false,
                );
            }
        }
        let state = self.feature_state();
        let signature = state.to_string();
        if signature != self.state_signature {
            let initial = self.state_signature.is_empty();
            self.state_signature = signature;
            if !initial && self.ready && !self.demo && self.pending == 0 {
                self.load_list(false);
                if self.kind == Kind::Messages && !self.selected.is_null() {
                    self.load_thread(false);
                }
            }
        }
        self.layout();
    }
    unsafe fn send(&mut self, mut request: Value, scoped: bool) -> bool {
        if self.demo {
            self.notice = "Preview · sample data · actions are disabled".into();
            InvalidateRect(self.hwnd, null(), 0);
            return false;
        }
        if !self.ready || self.pending >= 8 {
            self.notice = "Connect your phone, or wait for the current request to finish.".into();
            return false;
        }
        request["device"] = json!(self.device_id);
        request["__generation"] = self.dev()["generation"].clone();
        request["__view_generation"] = json!(crate::pages::view_generation(&self.dev()));
        request["__companion"] = json!(self.kind.tag());
        if scoped {
            request["__view"] = json!(self.view);
        }
        if let Some(tx) = &self.tx {
            if tx.send(request).is_ok() {
                self.pending += 1;
                return true;
            }
        }
        self.notice = "The Unity service is unavailable.".into();
        false
    }
    unsafe fn rpc(&mut self, action: &str, data: Value, scoped: bool) {
        let request =
            json!({"method":"rpc","feature":self.kind.feature(),"action":action,"data":data});
        self.send(request, scoped);
    }
    unsafe fn load_list(&mut self, more: bool) {
        self.list_serial += 1;
        let query = get_text(self.search).trim().to_owned();
        let method = if self.kind == Kind::Messages {
            if query.is_empty() {
                "listConversations"
            } else {
                "searchMessages"
            }
        } else if !query.is_empty() {
            "searchContacts"
        } else {
            match self.section {
                CONTACTS => "getContacts",
                FAVORITES => "getFavoriteContacts",
                _ => "getRecentCalls",
            }
        };
        let mut args = json!({"query":query,"limit":40,"archived":self.archived});
        if more && !self.cursor.is_null() {
            if self.kind == Kind::Messages {
                args["cursor"] = self.cursor.clone();
            } else {
                args["offset"] = self.cursor.clone();
            }
        }
        let request = json!({"method":"rpc","feature":self.kind.feature(),"action":method,"data":args,"__list":self.list_serial,"__append":more});
        self.send(request, false);
    }
    unsafe fn load_thread(&mut self, more: bool) {
        let id = text(&self.selected, "id");
        if id.is_empty() {
            return;
        }
        let mut args = json!({"threadId":id,"limit":60});
        if more && !self.thread_cursor.is_null() {
            args["cursor"] = self.thread_cursor.clone();
        }
        let request = json!({"method":"rpc","feature":"sms","action":"listMessages","data":args,"__append":more});
        self.send(request, true);
    }
    unsafe fn load_draft(&mut self) {
        let address = text(&self.selected, "address");
        if address.is_empty() {
            return;
        }
        let req = json!({"method":"rpc","feature":"sms","action":"getDraft","data":{"address":address},"__body":get_text(self.composer)});
        self.send(req, true);
    }
    unsafe fn abandon(&self) -> bool {
        if self.sending {
            return false;
        }
        if !self.dirty() {
            return true;
        }
        MessageBoxW(self.hwnd,wide("Your unsaved text will be discarded. Continue? Use Save draft to keep it on your phone.").as_ptr(),wide("Leave this draft?").as_ptr(),MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2)==IDYES
    }
    unsafe fn select(&mut self, row: Value) {
        if !self.abandon() {
            return;
        }
        self.view += 1;
        self.selected = row;
        self.show_detail = true;
        self.scroll = 0;
        self.history.clear();
        self.draft_version = None;
        self.saved_body.clear();
        self.restoring = true;
        set_text(self.composer, "");
        self.restoring = false;
        let number = if self.kind == Kind::Messages {
            text(&self.selected, "address")
        } else {
            text(&self.selected, "number")
        };
        set_text(self.recipient, &number);
        if self.demo {
            if self.kind == Kind::Messages {
                self.history = demo_history();
            }
            self.layout();
            return;
        }
        if self.kind == Kind::Messages {
            if !text(&self.selected, "threadId").is_empty() {
                self.selected["id"] = self.selected["threadId"].clone();
            }
            self.load_thread(false);
            self.load_draft();
            self.rpc("markRead", json!({"threadId":self.selected["id"]}), true);
        } else if self.section != RECENTS {
            self.rpc("getContact", json!({"contactId":self.selected["id"]}), true);
        }
        self.layout();
    }
    unsafe fn receive(&mut self, reply: &Reply) {
        self.pending = self.pending.saturating_sub(1);
        let action = text(&reply.request, "action");
        if text(&reply.request, "method") == "sms" {
            self.sending = false;
            self.enable();
        }
        if text(&reply.request, "device") != self.device_id
            || reply.request["__view_generation"]
                .as_str()
                .unwrap_or_else(|| reply.request["__generation"].as_str().unwrap_or(""))
                != crate::pages::view_generation(&self.dev())
        {
            return;
        }
        if let Some(view) = reply.request["__view"].as_u64() {
            if view != self.view {
                return;
            }
        }
        let result = match &reply.result {
            Ok(v) => v.clone(),
            Err(e) => {
                self.notice = e.clone();
                self.enable();
                InvalidateRect(self.hwnd, null(), 1);
                return;
            }
        };
        if !reply.request["__list"].is_null() {
            if reply.request["__list"].as_u64() != Some(self.list_serial) {
                return;
            }
            merge_items(
                &mut self.rows,
                entries(&result),
                reply.request["__append"] == true,
            );
            self.cursor = if self.kind == Kind::Messages {
                result["nextCursor"].clone()
            } else {
                result["nextOffset"].clone()
            };
            self.list_scroll = 0;
        } else if action == "listMessages" {
            merge_items(
                &mut self.history,
                entries(&result),
                reply.request["__append"] == true,
            );
            self.history
                .sort_by_key(|m| m["timestamp"].as_i64().unwrap_or(0));
            self.thread_cursor = result["nextCursor"].clone();
        } else if action == "getDraft" {
            if messages::draft_is_current(
                &reply.request,
                &get_text(self.recipient),
                &get_text(self.composer),
            ) {
                self.draft_version = result["version"].as_i64();
                self.saved_body = text(&result, "body");
                self.restoring = true;
                set_text(self.composer, &self.saved_body);
                self.restoring = false;
            }
        } else if action == "setDraft" {
            self.draft_version = result["version"].as_i64();
            self.saved_body = text(&reply.request["data"], "body");
            self.notice = "Draft saved to your phone.".into();
        } else if action == "resolveConversation" {
            self.view += 1;
            self.selected = result;
            let normalized = text(&self.selected, "address");
            if !normalized.is_empty() {
                set_text(self.recipient, &normalized);
            }
            self.load_thread(false);
            self.load_draft();
        } else if action == "listSubscriptions" || action == "getSimAccounts" {
            self.accounts = if result.is_array() {
                items(&result)
            } else {
                entries(&result)
            };
            SendMessageW(self.sim, CB_RESETCONTENT, 0, 0);
            SendMessageW(
                self.sim,
                CB_ADDSTRING,
                0,
                wide("Phone default").as_ptr() as isize,
            );
            for account in &self.accounts {
                SendMessageW(
                    self.sim,
                    CB_ADDSTRING,
                    0,
                    wide(&text(account, "label")).as_ptr() as isize,
                );
            }
            SendMessageW(self.sim, CB_SETCURSEL, 0, 0);
        } else if action == "getContact" {
            self.selected = result;
            let number = contact_number(&self.selected);
            set_text(self.recipient, &number);
        } else if text(&reply.request, "method") == "sms" {
            if !messages::submitted(&result) {
                self.notice="Submission uncertain. Your text is preserved. Check the phone before an explicit retry.".into();
            } else {
                self.notice = "Submitted to Android. Carrier status follows on the phone.".into();
                if get_text(self.composer) == text(&reply.request["data"], "body") {
                    self.saved_body.clear();
                    self.restoring = true;
                    set_text(self.composer, "");
                    self.restoring = false;
                }
                self.draft_version = None;
                self.load_draft();
                self.load_thread(false);
                self.load_list(false);
            }
        } else if action == "deleteConversation" {
            self.selected = Value::Null;
            self.history.clear();
            self.load_list(false);
        } else if action == "setConversation" {
            for key in ["pinned", "archived", "muted"] {
                if !reply.request["data"][key].is_null() {
                    self.selected[key] = reply.request["data"][key].clone();
                }
            }
            self.load_list(false);
        } else {
            self.notice = "Updated on your phone.".into();
            if self.kind == Kind::Phone {
                self.load_list(false);
            }
        }
        self.layout();
    }
    unsafe fn action(&mut self, id: usize) {
        match id {
            LIST_OPTIONS => {
                let menu = CreatePopupMenu();
                for (id, title) in [
                    (REFRESH, "Refresh"),
                    (MORE, "Load more"),
                    (SEARCH_NOW, "Search phone"),
                ] {
                    AppendMenuW(menu, MF_STRING, id, wide(title).as_ptr());
                }
                if self.kind == Kind::Messages {
                    AppendMenuW(
                        menu,
                        MF_STRING,
                        SHOW_ARCHIVED,
                        wide("Show / hide archived").as_ptr(),
                    );
                }
                let mut r: RECT = zeroed();
                GetWindowRect(self.button_handle(LIST_OPTIONS), &mut r);
                TrackPopupMenu(
                    menu,
                    TPM_RIGHTALIGN,
                    r.right,
                    r.bottom,
                    0,
                    self.hwnd,
                    null(),
                );
                DestroyMenu(menu);
            }
            BACK => {
                self.show_detail = false;
                self.layout();
                SetFocus(self.list);
            }
            REFRESH | SEARCH_NOW => {
                self.load_list(false);
                if self.kind == Kind::Messages && !self.selected.is_null() {
                    self.load_thread(false);
                }
            }
            MORE => {
                if !self.cursor.is_null() {
                    self.load_list(true);
                } else {
                    self.notice = "All items are loaded.".into();
                }
            }
            NEW => {
                if self.kind == Kind::Phone {
                    self.section = KEYPAD;
                    self.show_detail = true;
                    self.selected = Value::Null;
                    set_text(self.recipient, "");
                    self.layout();
                    SetFocus(self.recipient);
                } else if self.abandon() {
                    self.show_detail = true;
                    self.view += 1;
                    self.selected = Value::Null;
                    self.history.clear();
                    self.draft_version = None;
                    self.saved_body.clear();
                    set_text(self.composer, "");
                    set_text(self.recipient, "");
                    SetFocus(self.recipient);
                }
            }
            RECENTS | CONTACTS | FAVORITES | KEYPAD => {
                self.section = id;
                self.show_detail = id == KEYPAD;
                self.selected = Value::Null;
                self.list_scroll = 0;
                set_text(self.search, "");
                set_text(self.recipient, "");
                if id != KEYPAD {
                    if self.demo {
                        self.rows = demo_phone_rows();
                    } else {
                        self.load_list(false);
                    }
                }
                self.layout();
            }
            OPEN => {
                if self.abandon() {
                    let address = get_text(self.recipient);
                    if address.trim().is_empty() {
                        self.notice = "Enter a recipient phone number.".into();
                    } else {
                        self.view += 1;
                        self.selected = Value::Null;
                        self.history.clear();
                        self.draft_version = None;
                        self.saved_body.clear();
                        set_text(self.composer, "");
                        self.rpc("resolveConversation", json!({"address":address}), true);
                    }
                }
            }
            SAVE => {
                if let Some(version) = self.draft_version {
                    if text(&self.selected, "address") == get_text(self.recipient) {
                        self.rpc("setDraft",json!({"address":get_text(self.recipient),"body":get_text(self.composer),"expectedVersion":version}),true);
                    } else {
                        self.notice = "Open this recipient before saving.".into();
                    }
                } else {
                    self.notice = "Open a recipient and load its shared draft first.".into();
                }
            }
            RELOAD => {
                if self.abandon() {
                    self.load_draft();
                }
            }
            SEND => {
                if self.sending {
                    return;
                }
                let body = get_text(self.composer);
                let address = get_text(self.recipient);
                if body.trim().is_empty() || body.len() > 4096 {
                    self.notice = "Enter a message up to 4096 UTF-8 bytes.".into();
                } else if self.draft_version.is_none() || text(&self.selected, "address") != address
                {
                    self.notice = "Open this recipient and load its shared draft first.".into();
                } else {
                    let mut data =
                        json!({"address":address,"body":body,"draftVersion":self.draft_version});
                    let index = SendMessageW(self.sim, CB_GETCURSEL, 0, 0);
                    if index > 0 {
                        if let Some(account) = self.accounts.get(index as usize - 1) {
                            data["subscriptionId"] = account["id"].clone();
                        }
                    }
                    self.sending = self.send(json!({"method":"sms","data":data}), true);
                    self.enable();
                }
            }
            CALL => {
                let number = get_text(self.recipient);
                if number.trim().is_empty() {
                    self.notice = "Enter a number or select a contact.".into();
                } else {
                    let mut args = json!({"number":number});
                    let i = SendMessageW(self.sim, CB_GETCURSEL, 0, 0);
                    if i > 0 {
                        if let Some(sim) = self.accounts.get(i as usize - 1) {
                            args["simId"] = sim["id"].clone();
                        }
                    }
                    self.rpc("placeCall", args, true);
                }
            }
            ANSWER | END | HOLD => {
                let calls = items(&self.feature_state()["phone_state"]["calls"]);
                let call = calls.iter().find(|c| match id {
                    ANSWER => c["canAnswer"] == true,
                    END => c["canEnd"] == true,
                    _ => c["canHold"] == true || c["canResume"] == true,
                });
                if let Some(call) = call {
                    let method = if id == ANSWER {
                        "answerCall"
                    } else if id == END {
                        "endCall"
                    } else if call["canResume"] == true {
                        "resumeCall"
                    } else {
                        "holdCall"
                    };
                    self.rpc(method, json!({"callId":call["id"]}), true);
                } else {
                    self.notice = "There is no call available for this action.".into();
                }
            }
            MUTE => self.rpc(
                "setMuted",
                json!({"enabled":self.feature_state()["phone_state"]["muted"]!=true}),
                true,
            ),
            EDIT => {
                if !self.selected.is_null() {
                    self.rpc(
                        "editContactOnPhone",
                        json!({"contactId":self.selected["id"]}),
                        true,
                    );
                }
            }
            MESSAGE => {
                let address = get_text(self.recipient);
                if !address.is_empty() {
                    let request = json!({"address":address});
                    let owner = GetWindow(self.hwnd, GW_OWNER);
                    SendMessageW(owner, OPEN_MESSAGES, 0, &request as *const _ as isize);
                }
            }
            OPTIONS => self.menu(),
            SHOW_ARCHIVED => {
                self.archived = !self.archived;
                self.load_list(false);
            }
            EARLIER => {
                if !self.thread_cursor.is_null() {
                    self.load_thread(true);
                } else {
                    self.notice = "All messages in this conversation are loaded.".into();
                }
            }
            PIN | ARCHIVE | MUTED => {
                if !self.selected.is_null() {
                    let key = match id {
                        PIN => "pinned",
                        ARCHIVE => "archived",
                        _ => "muted",
                    };
                    let mut args = json!({"threadId":self.selected["id"]});
                    args[key] = json!(self.selected[key] != true);
                    self.rpc("setConversation", args, true);
                }
            }
            DELETE => {
                if !self.selected.is_null()
                    && MessageBoxW(
                        self.hwnd,
                        wide("Delete this SMS conversation from your phone?").as_ptr(),
                        wide("Delete conversation?").as_ptr(),
                        MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2,
                    ) == IDYES
                {
                    self.rpc(
                        "deleteConversation",
                        json!({"threadId":self.selected["id"]}),
                        true,
                    );
                }
            }
            FAVORITE => {
                if !self.selected.is_null() {
                    self.rpc("setContactFavorite",json!({"contactId":self.selected["id"],"starred":self.selected["starred"]!=true}),true);
                }
            }
            100..=111 => {
                let digit = "123456789*0#".chars().nth(id - 100).unwrap();
                let mut value = get_text(self.recipient);
                value.push(digit);
                set_text(self.recipient, &value);
            }
            _ => {}
        }
        self.layout();
        if id == NEW {
            SetFocus(self.recipient);
        }
    }
    unsafe fn menu(&self) {
        let menu = CreatePopupMenu();
        if self.kind == Kind::Messages {
            for (id, label) in [
                (SAVE, "Save draft to phone"),
                (RELOAD, "Reload shared draft"),
                (PIN, "Pin / unpin"),
                (ARCHIVE, "Archive / unarchive"),
                (MUTED, "Mute / unmute alerts"),
                (DELETE, "Delete conversation…"),
                (SHOW_ARCHIVED, "Show / hide archived conversations"),
                (EARLIER, "Load earlier messages"),
            ] {
                AppendMenuW(menu, MF_STRING, id, wide(label).as_ptr());
            }
        } else {
            AppendMenuW(
                menu,
                MF_STRING,
                FAVORITE,
                wide("Favorite / remove favorite").as_ptr(),
            );
        }
        let mut p: POINT = zeroed();
        GetCursorPos(&mut p);
        TrackPopupMenu(menu, TPM_RIGHTBUTTON, p.x, p.y, 0, self.hwnd, null());
        DestroyMenu(menu);
    }
    unsafe fn demo_data(&mut self) {
        self.rows = if self.kind == Kind::Phone {
            demo_phone_rows()
        } else {
            demo_conversations()
        };
        self.selected = self.rows[0].clone();
        if self.kind == Kind::Messages {
            self.history = demo_history();
            set_text(self.recipient, &text(&self.selected, "address"));
        } else {
            set_text(self.recipient, &text(&self.selected, "number"));
        }
        SendMessageW(
            self.sim,
            CB_ADDSTRING,
            0,
            wide("Phone default").as_ptr() as isize,
        );
        SendMessageW(self.sim, CB_SETCURSEL, 0, 0);
        self.notice.clear();
    }
    unsafe fn paint(&self) {
        let mut ps: PAINTSTRUCT = zeroed();
        let dc = BeginPaint(self.hwnd, &mut ps);
        let mut client: RECT = zeroed();
        GetClientRect(self.hwnd, &mut client);
        let mem = CreateCompatibleDC(dc);
        let bitmap = CreateCompatibleBitmap(dc, client.right.max(1), client.bottom.max(1));
        let old = SelectObject(mem, bitmap);
        let l = self.geometry();
        let (w, h, x, cw) = (l.width, l.height, l.content_x, l.content_width);
        let p = self.palette();
        let rect = |x, y, w, h| RECT {
            left: self.s(x),
            top: self.s(y),
            right: self.s(x + w),
            bottom: self.s(y + h),
        };
        let draw = |value: &str, x, y, w, h, font, color, flags| {
            SelectObject(mem, font);
            SetBkMode(mem, TRANSPARENT as i32);
            SetTextColor(mem, color);
            let mut r = rect(x, y, w, h);
            DrawTextW(mem, wide(value).as_ptr(), -1, &mut r, flags | DT_NOPREFIX);
        };
        fill(mem, rect(0, 0, w, h), p.background);
        if l.list_visible {
            fill(mem, rect(0, 0, l.list_width, h), p.sidebar);
            draw(
                if self.kind == Kind::Phone {
                    "Phone"
                } else {
                    "Messages"
                },
                22,
                19,
                l.list_width - 150,
                32,
                self.large,
                p.text,
                DT_LEFT | DT_SINGLELINE,
            );
            fill(mem, rect(16, 64, l.list_width - 32, 36), p.surface);
            if self.demo {
                draw(
                    "Preview · sample data",
                    18,
                    h - 25,
                    l.list_width - 36,
                    18,
                    self.small,
                    p.secondary,
                    DT_LEFT | DT_SINGLELINE,
                );
            }
            if self.filtered_rows().is_empty() {
                draw(
                    &self.empty_hint(),
                    24,
                    l.list_top(self.kind == Kind::Phone) + 50,
                    l.list_width - 48,
                    70,
                    self.font,
                    p.secondary,
                    DT_CENTER | DT_WORDBREAK,
                );
            }
        }
        if l.detail_visible {
            let title_x = x + if l.compact { 84 } else { 24 };
            draw(
                if self.kind == Kind::Messages {
                    if self.selected.is_null() {
                        "New message".into()
                    } else {
                        display_name(&self.selected)
                    }
                } else {
                    if self.section == KEYPAD {
                        "Keypad".into()
                    } else {
                        "Phone".into()
                    }
                }
                .as_str(),
                title_x,
                18,
                cw - (title_x - x) - 74,
                25,
                self.bold,
                p.text,
                DT_LEFT | DT_END_ELLIPSIS | DT_SINGLELINE,
            );

            if self.kind == Kind::Messages {
                if self.selected.is_null() {
                    draw("To", x + 20, 94, 25, 22, self.font, p.secondary, DT_LEFT);
                }
                let editor_h =
                    (SendMessageW(self.composer, EM_GETLINECOUNT, 0, 0).clamp(1, 4) as i32 * 20
                        + 20)
                        .clamp(44, 100);
                let editor_y = h - editor_h - if self.accounts.len() > 1 { 48 } else { 20 };
                let chat_top = if self.selected.is_null() { 134 } else { 86 };
                let chat_bottom = editor_y - 40;
                let clip = rect(x + 12, chat_top, cw - 24, (chat_bottom - chat_top).max(1));
                let saved = SaveDC(mem);
                IntersectClipRect(mem, clip.left, clip.top, clip.right, clip.bottom);
                if self.history.is_empty() {
                    draw(
                        if self.selected.is_null() {
                            "Start a conversation"
                        } else {
                            "No messages yet"
                        },
                        x + 24,
                        chat_top + 60,
                        cw - 48,
                        36,
                        self.large,
                        p.secondary,
                        DT_CENTER | DT_WORDBREAK,
                    );
                    draw(
                        "Choose a conversation or open a recipient.",
                        x + 30,
                        chat_top + 110,
                        cw - 60,
                        50,
                        self.font,
                        p.secondary,
                        DT_CENTER | DT_WORDBREAK,
                    );
                }
                let maxwidth = (cw * 76 / 100).clamp(120, 500);
                let mut bubbles = vec![];
                let mut total = 0;
                let mut previous_group = String::new();
                for (index, item) in self.history.iter().enumerate() {
                    let body = text(item, "body");
                    SelectObject(mem, self.font);
                    let mut measure = RECT {
                        left: 0,
                        top: 0,
                        right: self.s(maxwidth - 36),
                        bottom: 0,
                    };
                    DrawTextW(
                        mem,
                        wide(&body).as_ptr(),
                        -1,
                        &mut measure,
                        DT_CALCRECT | DT_WORDBREAK | DT_NOPREFIX,
                    );
                    let bh = ((measure.bottom * 96 + self.dpi as i32 - 1) / self.dpi as i32 + 26)
                        .max(40);
                    let bw = ((measure.right * 96 + self.dpi as i32 - 1) / self.dpi as i32 + 36)
                        .clamp(60, maxwidth);
                    let (date, time) = ui::timestamp(item["timestamp"].as_i64().unwrap_or(0));
                    let group = if !date.is_empty() && date != previous_group {
                        previous_group = date.clone();
                        format!("{date} · {time}")
                    } else {
                        String::new()
                    };
                    let outgoing = item["type"].as_i64().unwrap_or(1) != 1;
                    let next_same = self
                        .history
                        .get(index + 1)
                        .is_some_and(|next| (next["type"].as_i64().unwrap_or(1) != 1) == outgoing);
                    let caption = if outgoing
                        && (!next_same
                            || item["type"] == 5
                            || item["status"].as_i64().is_some_and(|s| s >= 64))
                    {
                        message_status(item)
                    } else {
                        String::new()
                    };
                    total += bh
                        + 12
                        + if group.is_empty() { 0 } else { 32 }
                        + if caption.is_empty() { 0 } else { 21 };
                    bubbles.push((body, bw, bh, outgoing, group, caption));
                }
                let available = chat_bottom - chat_top - 16;
                let mut y = chat_top
                    + 8
                    + (available - total).min(0)
                    + self.scroll.min((total - available).max(0));
                for (body, bw, bh, outgoing, group, caption) in bubbles {
                    if !group.is_empty() {
                        draw(
                            &group,
                            x + 20,
                            y,
                            cw - 40,
                            20,
                            self.small,
                            p.secondary,
                            DT_CENTER | DT_SINGLELINE,
                        );
                        y += 32;
                    }
                    let bx = if outgoing { w - bw - 24 } else { x + 24 };
                    fill(
                        mem,
                        rect(bx, y, bw, bh),
                        if outgoing { p.outgoing } else { p.incoming },
                    );
                    draw(
                        &body,
                        bx + 14,
                        y + 9,
                        bw - 28,
                        bh - 16,
                        self.font,
                        if outgoing { p.outgoing_text } else { p.text },
                        DT_LEFT | DT_WORDBREAK,
                    );
                    y += bh;
                    if !caption.is_empty() {
                        draw(
                            &caption,
                            if outgoing { x + 20 } else { bx },
                            y + 4,
                            if outgoing { cw - 44 } else { cw - 48 },
                            17,
                            self.small,
                            p.secondary,
                            if outgoing { DT_RIGHT } else { DT_LEFT },
                        );
                        y += 21;
                    }
                    y += 12;
                }
                RestoreDC(mem, saved);
                fill(mem, rect(x + 16, editor_y, cw - 32, editor_h), p.border);
                fill(
                    mem,
                    rect(x + 17, editor_y + 1, cw - 34, editor_h - 2),
                    p.surface,
                );
                if !self.notice.is_empty() {
                    draw(
                        &self.notice,
                        x + 20,
                        editor_y - 28,
                        cw - 40,
                        22,
                        self.small,
                        p.secondary,
                        DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS,
                    );
                }
            } else {
                let center = l.center();
                let calls = self.active_calls();
                let keypad = self.section == KEYPAD && calls.is_empty();
                if !keypad {
                    let name = if let Some(call) = calls.first() {
                        display_name(call)
                    } else if self.selected.is_null() {
                        "Your phone, connected".into()
                    } else {
                        display_name(&self.selected)
                    };
                    let size = if h < 600 { 76 } else { 104 };
                    let top = if h < 600 { 92 } else { 108 };
                    fill(mem, rect(center - size / 2, top, size, size), p.incoming);
                    draw(
                        &initials(&name),
                        center - size / 2,
                        top + size / 3,
                        size,
                        size / 2,
                        self.avatar_font,
                        p.secondary,
                        DT_CENTER | DT_SINGLELINE,
                    );
                    draw(
                        &name,
                        x + 24,
                        top + size + 22,
                        cw - 48,
                        36,
                        self.large,
                        p.text,
                        DT_CENTER | DT_SINGLELINE | DT_END_ELLIPSIS,
                    );
                    if !calls.is_empty() {
                        let summary = calls
                            .iter()
                            .map(|c| text(c, "status"))
                            .filter(|s| !s.is_empty())
                            .collect::<Vec<_>>()
                            .join(" · ");
                        draw(
                            &summary,
                            x + 24,
                            top + size + 68,
                            cw - 48,
                            42,
                            self.font,
                            p.secondary,
                            DT_CENTER | DT_WORDBREAK,
                        );
                    } else if self.selected.is_null() {
                        draw(
                            "Select a contact or use the keypad",
                            x + 24,
                            top + size + 65,
                            cw - 48,
                            25,
                            self.font,
                            p.secondary,
                            DT_CENTER | DT_SINGLELINE | DT_END_ELLIPSIS,
                        );
                    }
                }
                if !self.notice.is_empty() {
                    draw(
                        &self.notice,
                        x + 20,
                        h - 28,
                        cw - 40,
                        20,
                        self.small,
                        p.secondary,
                        DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS,
                    );
                }
            }
        }
        BitBlt(dc, 0, 0, client.right, client.bottom, mem, 0, 0, SRCCOPY);
        SelectObject(mem, old);
        DeleteObject(bitmap);
        DeleteDC(mem);
        EndPaint(self.hwnd, &ps);
    }
    unsafe fn draw_row(&self, item: &DRAWITEMSTRUCT) {
        if item.itemID == u32::MAX {
            return;
        }
        let rows = self.filtered_rows();
        let Some(row) = rows.get(item.itemID as usize) else {
            return;
        };
        let p = self.palette();
        let selected = item.itemState & ODS_SELECTED != 0;
        fill(item.hDC, item.rcItem, p.sidebar);
        let mut r = item.rcItem;
        InflateRect(&mut r, -self.s(3), -self.s(3));
        if selected {
            fill(item.hDC, r, p.selection);
        }
        let left = r.left + self.s(12);
        let top = r.top + self.s(12);
        let name = display_name(row);
        fill(
            item.hDC,
            RECT {
                left,
                top,
                right: left + self.s(40),
                bottom: top + self.s(40),
            },
            if self.dark {
                rgb(93, 98, 110)
            } else {
                rgb(112, 120, 136)
            },
        );
        let draw = |text: &str, mut bounds: RECT, font, color, flags| {
            SelectObject(item.hDC, font);
            SetBkMode(item.hDC, TRANSPARENT as i32);
            SetTextColor(item.hDC, color);
            DrawTextW(
                item.hDC,
                wide(text).as_ptr(),
                -1,
                &mut bounds,
                flags | DT_NOPREFIX | DT_SINGLELINE | DT_END_ELLIPSIS,
            );
        };
        draw(
            &initials(&name),
            RECT {
                left,
                top: top + self.s(10),
                right: left + self.s(40),
                bottom: top + self.s(34),
            },
            self.bold,
            rgb(255, 255, 255),
            DT_CENTER,
        );
        let text_left = left + self.s(52);
        draw(
            &name,
            RECT {
                left: text_left,
                top,
                right: r.right - self.s(18),
                bottom: top + self.s(22),
            },
            self.bold,
            if selected { p.selected_text } else { p.text },
            DT_LEFT,
        );
        let detail = if self.kind == Kind::Messages {
            let preview = text(row, "preview");
            if preview.is_empty() {
                text(row, "body")
            } else {
                preview
            }
        } else {
            let number = text(row, "number");
            if row["type"] == 3 {
                format!("Missed · {number}")
            } else {
                number
            }
        };
        draw(
            &detail,
            RECT {
                left: text_left,
                top: top + self.s(27),
                right: r.right - self.s(14),
                bottom: r.bottom - self.s(4),
            },
            self.small,
            if row["type"] == 3 {
                if self.dark {
                    rgb(255, 151, 151)
                } else {
                    rgb(179, 51, 51)
                }
            } else if selected {
                p.selected_text
            } else {
                p.secondary
            },
            DT_LEFT,
        );
        if row["unread"] == true {
            fill(
                item.hDC,
                RECT {
                    left: r.right - self.s(13),
                    top: top + self.s(5),
                    right: r.right - self.s(7),
                    bottom: top + self.s(11),
                },
                p.accent,
            );
        }
        if item.itemState & ODS_FOCUS != 0 {
            InflateRect(&mut r, -2, -2);
            DrawFocusRect(item.hDC, &r);
        }
    }

    unsafe fn draw_button(&self, item: &DRAWITEMSTRUCT) {
        let id = item.CtlID as usize;
        let disabled = item.itemState & ODS_DISABLED != 0;
        let pressed = item.itemState & ODS_SELECTED != 0;
        let primary = matches!(id, SEND | CALL | ANSWER);
        let danger = id == END;
        let digit = (100..112).contains(&id);
        let selected = self.section == id && matches!(id, RECENTS | CONTACTS | FAVORITES | KEYPAD);
        let p = self.palette();
        let sidebar = matches!(
            id,
            NEW | LIST_OPTIONS
                | REFRESH
                | SEARCH_NOW
                | MORE
                | RECENTS
                | CONTACTS
                | FAVORITES
                | KEYPAD
        );
        let bg = if disabled {
            if sidebar {
                p.sidebar
            } else {
                p.incoming
            }
        } else if selected {
            p.selection
        } else if pressed {
            p.border
        } else if p.high_contrast && (primary || danger) {
            p.accent
        } else if danger {
            rgb(192, 50, 49)
        } else if primary {
            if self.kind == Kind::Messages {
                rgb(32, 104, 206)
            } else {
                rgb(31, 126, 61)
            }
        } else if digit {
            p.incoming
        } else if sidebar {
            p.sidebar
        } else {
            p.surface
        };
        fill(
            item.hDC,
            item.rcItem,
            if sidebar { p.sidebar } else { p.background },
        );
        if digit {
            fill(item.hDC, item.rcItem, bg);
        } else {
            fill(item.hDC, item.rcItem, bg);
        }
        SelectObject(
            item.hDC,
            if digit {
                self.large
            } else if primary {
                self.bold
            } else {
                self.small
            },
        );
        SetBkMode(item.hDC, TRANSPARENT as i32);
        SetTextColor(
            item.hDC,
            if disabled {
                p.secondary
            } else if p.high_contrast && (primary || danger) {
                p.selected_text
            } else if primary || danger {
                rgb(255, 255, 255)
            } else if selected {
                p.selected_text
            } else {
                p.text
            },
        );
        let mut r = item.rcItem;
        let label = match id {
            SEND => "↑".into(),
            OPTIONS | LIST_OPTIONS => "•••".into(),
            _ => get_text(item.hwndItem),
        };
        DrawTextW(
            item.hDC,
            wide(&label).as_ptr(),
            -1,
            &mut r,
            DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX,
        );
        if item.itemState & ODS_FOCUS != 0 {
            InflateRect(&mut r, -self.s(4), -self.s(4));
            DrawFocusRect(item.hDC, &r);
        }
    }
}

fn message_status(item: &Value) -> String {
    let kind = item["type"].as_i64().unwrap_or(1);
    let status = item["status"].as_i64();
    if kind == 5 {
        "Failed".into()
    } else if kind == 4 || kind == 6 {
        "Sending".into()
    } else if status == Some(0) {
        "Delivered".into()
    } else if status.is_some_and(|s| s >= 64) {
        "Delivery failed".into()
    } else if kind == 2 {
        "Sent".into()
    } else {
        String::new()
    }
}

fn get_text_safe(hwnd: HWND) -> String {
    if hwnd.is_null() {
        String::new()
    } else {
        unsafe { get_text(hwnd) }
    }
}
fn display_name(v: &Value) -> String {
    for key in ["name", "address", "number"] {
        let value = text(v, key);
        if !value.is_empty() {
            return value;
        }
    }
    "Unknown".into()
}
fn contact_number(v: &Value) -> String {
    let number = text(v, "number");
    if !number.is_empty() {
        return number;
    }
    items(&v["fields"])
        .iter()
        .find(|f| text(f, "mime").contains("phone"))
        .map(|f| text(f, "value"))
        .unwrap_or_default()
}
fn initials(name: &str) -> String {
    name.split_whitespace()
        .filter_map(|w| w.chars().next())
        .take(2)
        .collect::<String>()
        .to_uppercase()
}
fn is_ready(d: &Value, kind: Kind) -> bool {
    let feature = kind.feature();
    !items(&d["links"]).is_empty()
        && !items(&d["disabled"]).contains(&json!(feature))
        && items(&d["capabilities"])
            .iter()
            .any(|c| c["id"] == feature && c["status"] == "available")
        && d["state"][feature]["integration_state"] == "connected"
        && d["state"][feature]["source"]
            == if kind == Kind::Messages {
                "unity_messages"
            } else {
                "unity_phone"
            }
        && (kind != Kind::Messages || d["state"][feature]["messages_state"]["available"] == true)
}
fn merge_items(target: &mut Vec<Value>, incoming: Vec<Value>, append: bool) {
    if !append {
        target.clear();
    }
    for item in incoming {
        target.retain(|r| r["id"] != item["id"]);
        target.push(item);
    }
}
unsafe fn fill(dc: HDC, r: RECT, color: u32) {
    let b = CreateSolidBrush(color);
    FillRect(dc, &r, b);
    DeleteObject(b);
}
unsafe extern "system" fn procedure(hwnd: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    if msg == WM_NCCREATE {
        let ptr = (*(l as *const CREATESTRUCTW)).lpCreateParams as *mut Window;
        (*ptr).hwnd = hwnd;
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, ptr as isize);
    }
    let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut Window;
    if ptr.is_null() {
        return DefWindowProcW(hwnd, msg, w, l);
    }
    let state = &mut *ptr;
    match msg {
        WM_CREATE => {
            state.create();
            0
        }
        WM_PAINT => {
            state.paint();
            0
        }
        WM_ERASEBKGND => 1,
        WM_MEASUREITEM => {
            (*(l as *mut MEASUREITEMSTRUCT)).itemHeight =
                state.s(if state.kind == Kind::Messages { 80 } else { 72 }) as u32;
            1
        }
        WM_SETTINGCHANGE | WM_THEMECHANGED => {
            state.theme(state.dark);
            0
        }
        WM_TIMER if w == SEARCH_TIMER => {
            KillTimer(hwnd, SEARCH_TIMER);
            if state.ready && !state.demo {
                state.load_list(false);
            }
            0
        }
        WM_SIZE => {
            state.layout();
            0
        }
        WM_GETMINMAXINFO => {
            let m = &mut *(l as *mut MINMAXINFO);
            m.ptMinTrackSize = POINT {
                x: state.s(380),
                y: state.s(500),
            };
            0
        }
        WM_DPICHANGED => {
            state.dpi = (w & 0xffff) as u32;
            let r = &*(l as *const RECT);
            SetWindowPos(
                hwnd,
                null_mut(),
                r.left,
                r.top,
                r.right - r.left,
                r.bottom - r.top,
                SWP_NOZORDER | SWP_NOACTIVATE,
            );
            state.fonts();
            SendMessageW(
                state.list,
                LB_SETITEMHEIGHT,
                0,
                state.s(if state.kind == Kind::Messages { 80 } else { 72 }) as isize,
            );
            for h in [
                state.list,
                state.search,
                state.recipient,
                state.composer,
                state.device,
                state.sim,
            ] {
                SendMessageW(h, WM_SETFONT, state.font as usize, 1);
            }
            state.layout();
            0
        }
        WM_COMMAND => {
            let id = w & 0xffff;
            let notification = (w >> 16) & 0xffff;
            if id == LIST && notification == LBN_SELCHANGE as usize && !state.rebuilding {
                let index = SendMessageW(state.list, LB_GETCURSEL, 0, 0) as usize;
                let row = state.filtered_rows().get(index).map(|r| (*r).clone());
                if let Some(row) = row {
                    if state.selected.is_null() || row["id"] != state.selected["id"] {
                        state.select(row);
                    } else {
                        state.show_detail = true;
                        state.layout();
                    }
                }
                return 0;
            }
            if id == SEARCH && notification == EN_CHANGE as usize && !state.rebuilding {
                state.update_list();
                SetTimer(hwnd, SEARCH_TIMER, 350, None);
                return 0;
            }
            if id == COMPOSER && notification == EN_CHANGE as usize && !state.restoring {
                state.layout();
                return 0;
            }
            if id == DEVICE && notification == CBN_SELCHANGE as usize && !state.rebuilding {
                let idx = SendMessageW(state.device, CB_GETCURSEL, 0, 0) as usize;
                let devices = items(&state.snapshot["devices"]);
                if let Some(device) = devices.get(idx) {
                    if state.abandon() {
                        state.device_id = text(device, "id");
                        state.stamp.clear();
                        set_text(state.composer, "");
                        state.saved_body.clear();
                        state.sync(state.snapshot.clone());
                    } else {
                        let old = devices
                            .iter()
                            .position(|d| text(d, "id") == state.device_id)
                            .unwrap_or(0);
                        state.rebuilding = true;
                        SendMessageW(state.device, CB_SETCURSEL, old, 0);
                        state.rebuilding = false;
                    }
                }
                return 0;
            }
            if notification == BN_CLICKED as usize {
                PostMessageW(hwnd, DO, id, 0);
            }
            0
        }
        DO => {
            state.action(w);
            0
        }
        WM_DRAWITEM => {
            let item = &*(l as *const DRAWITEMSTRUCT);
            if item.CtlType == ODT_LISTBOX {
                state.draw_row(item);
            } else {
                state.draw_button(item);
            }
            1
        }
        WM_MOUSEWHEEL => {
            let delta = ((w >> 16) & 0xffff) as i16 as i32;
            state.scroll = (state.scroll + delta / 3).clamp(0, 50000);
            InvalidateRect(hwnd, null(), 0);
            0
        }
        WM_CTLCOLORSTATIC | WM_CTLCOLOREDIT | WM_CTLCOLORLISTBOX => {
            SetTextColor(w as HDC, state.fg());
            let color = if l as HWND == state.list {
                state.side()
            } else if l as HWND == state.recipient && state.kind == Kind::Phone {
                state.bg()
            } else {
                state.palette().surface
            };
            SetBkColor(w as HDC, color);
            SetDCBrushColor(w as HDC, color);
            GetStockObject(DC_BRUSH) as isize
        }
        SNAPSHOT => {
            state.sync((*(l as *const Value)).clone());
            0
        }
        COMPOSE => {
            let request = &*(l as *const Value);
            if state.abandon() {
                state.show_detail = true;
                state.view += 1;
                state.selected = Value::Null;
                state.history.clear();
                state.saved_body.clear();
                state.draft_version = None;
                set_text(state.composer, "");
                set_text(state.recipient, &text(request, "address"));
                if !state.demo {
                    state.action(OPEN);
                } else {
                    state.notice = "Preview · recipient selected · commands disabled".into();
                    state.layout();
                }
            }
            0
        }
        REPLY => {
            state.receive(&*(l as *const Reply));
            0
        }
        THEME => {
            state.theme(w != 0);
            0
        }
        WM_CLOSE => {
            if state.sending {
                state.notice = "Wait for the current SMS submission to finish.".into();
                InvalidateRect(hwnd, null(), 1);
            } else {
                ShowWindow(hwnd, SW_HIDE);
            }
            0
        }
        WM_NCDESTROY => {
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
            let owned = Box::from_raw(ptr);
            for f in [
                owned.font,
                owned.bold,
                owned.small,
                owned.large,
                owned.avatar_font,
                owned.brush,
            ] {
                if !f.is_null() {
                    DeleteObject(f);
                }
            }
            DefWindowProcW(hwnd, msg, w, l)
        }
        _ => DefWindowProcW(hwnd, msg, w, l),
    }
}

pub unsafe fn open(
    owner: HWND,
    kind: Kind,
    tx: Option<Sender<Value>>,
    snapshot: &Value,
    demo: bool,
    dark: bool,
    hidden: bool,
) -> HWND {
    let instance = GetModuleHandleW(null());
    let name = wide(CLASS);
    let class = WNDCLASSEXW {
        cbSize: size_of::<WNDCLASSEXW>() as u32,
        lpfnWndProc: Some(procedure),
        hInstance: instance,
        hCursor: LoadCursorW(null_mut(), IDC_ARROW),
        lpszClassName: name.as_ptr(),
        hIcon: LoadIconW(instance, crate::make_int_resource(1)),
        ..zeroed()
    };
    RegisterClassExW(&class);
    let ptr = Box::into_raw(Box::new(Window::new(
        kind,
        tx,
        snapshot.clone(),
        demo,
        dark,
    )));
    let dpi = GetDpiForWindow(owner).max(96) as i32;
    let mut work: RECT = zeroed();
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &mut work as *mut _ as *mut _, 0);
    let width = (1040 * dpi / 96).min((work.right - work.left - 32).max(380 * dpi / 96));
    let height = (760 * dpi / 96).min((work.bottom - work.top - 32).max(500 * dpi / 96));
    let hwnd = CreateWindowExW(
        WS_EX_APPWINDOW,
        name.as_ptr(),
        wide(&if demo {
            format!("{} · Preview", kind.title())
        } else {
            kind.title().into()
        })
        .as_ptr(),
        WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
        CW_USEDEFAULT,
        CW_USEDEFAULT,
        width,
        height,
        owner,
        null_mut(),
        instance,
        ptr.cast(),
    );
    if !hwnd.is_null() && !hidden {
        ShowWindow(hwnd, SW_SHOW);
        SetForegroundWindow(hwnd);
    }
    hwnd
}
pub unsafe fn sync(hwnd: HWND, snapshot: &Value) {
    if !hwnd.is_null() && IsWindow(hwnd) != 0 {
        SendMessageW(hwnd, SNAPSHOT, 0, snapshot as *const _ as isize);
    }
}
pub unsafe fn receive(hwnd: HWND, reply: &Reply) {
    if !hwnd.is_null() && IsWindow(hwnd) != 0 {
        SendMessageW(hwnd, REPLY, 0, reply as *const _ as isize);
    }
}
pub unsafe fn compose(hwnd: HWND, request: &Value) {
    if !hwnd.is_null() && IsWindow(hwnd) != 0 {
        SendMessageW(hwnd, COMPOSE, 0, request as *const _ as isize);
    }
}
pub unsafe fn probe(hwnd: HWND) {
    if hwnd.is_null() || IsWindow(hwnd) == 0 {
        return;
    }
    let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut Window;
    if !ptr.is_null() {
        let state = &*ptr;
        if let Some(tx) = &state.tx {
            let _ =
                tx.send(json!({"method":"snapshot","__companion":state.kind.tag(),"__probe":true}));
        }
    }
}
pub unsafe fn theme(hwnd: HWND, dark: bool) {
    if !hwnd.is_null() && IsWindow(hwnd) != 0 {
        SendMessageW(hwnd, THEME, dark as usize, 0);
    }
}
pub unsafe fn dialog(hwnd: HWND, msg: &MSG) -> bool {
    if hwnd.is_null() || IsWindow(hwnd) == 0 || (msg.hwnd != hwnd && IsChild(hwnd, msg.hwnd) == 0) {
        return false;
    }
    let state = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut Window;
    if !state.is_null() && msg.message == WM_KEYDOWN {
        let state = &mut *state;
        let ctrl = GetKeyState(VK_CONTROL as i32) < 0;
        if ctrl && msg.wParam == 'F' as usize {
            state.show_detail = false;
            state.layout();
            SetFocus(state.search);
            return true;
        }
        if ctrl && msg.wParam == 'N' as usize {
            PostMessageW(hwnd, DO, NEW, 0);
            return true;
        }
        if msg.wParam == VK_ESCAPE as usize && state.geometry().compact && state.show_detail {
            state.show_detail = false;
            state.layout();
            SetFocus(state.list);
            return true;
        }
        if msg.wParam == VK_RETURN as usize {
            if msg.hwnd == state.list {
                state.show_detail = true;
                state.layout();
                return true;
            }
            if msg.hwnd == state.search {
                PostMessageW(hwnd, DO, SEARCH_NOW, 0);
                return true;
            }
            if msg.hwnd == state.recipient {
                PostMessageW(
                    hwnd,
                    DO,
                    if state.kind == Kind::Phone {
                        CALL
                    } else {
                        OPEN
                    },
                    0,
                );
                return true;
            }
            if msg.hwnd == state.composer && GetKeyState(VK_SHIFT as i32) >= 0 {
                PostMessageW(hwnd, DO, SEND, 0);
                return true;
            }
        }
    }
    IsDialogMessageW(hwnd, msg) != 0
}
pub unsafe fn can_quit(hwnd: HWND) -> bool {
    if hwnd.is_null() || IsWindow(hwnd) == 0 {
        return true;
    }
    let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut Window;
    if ptr.is_null() {
        return true;
    }
    let state = &*ptr;
    if state.sending {
        MessageBoxW(
            hwnd,
            wide("Wait for the current SMS submission to finish before quitting Unity.").as_ptr(),
            wide("SMS submission in progress").as_ptr(),
            MB_OK,
        );
        return false;
    }
    !state.dirty()||MessageBoxW(hwnd,wide("Quit Unity and discard the unsaved message? Use Save draft to keep it on your phone.").as_ptr(),wide("Unsaved message").as_ptr(),MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2)==IDYES
}

/// Isolated UI contract checks. The sender below is a local test queue;
/// no device host, listener, or phone command is started.
pub unsafe fn smoke(owner: HWND) -> Value {
    let snapshot = json!({"devices":[{"id":"test","name":"Test phone","generation":"test-session","links":["lan"],"disabled":[],"capabilities":[{"id":"sms","status":"available"},{"id":"call_control","status":"available"}],"state":{"sms":{"source":"unity_messages","integration_state":"connected","messages_state":{"available":true,"epoch":"test"}},"call_control":{"source":"unity_phone","integration_state":"connected"}}}]});
    let (tx, rx) = std::sync::mpsc::channel();
    let phone = open(
        owner,
        Kind::Phone,
        Some(tx.clone()),
        &snapshot,
        false,
        false,
        true,
    );
    let messages = open(
        owner,
        Kind::Messages,
        Some(tx),
        &snapshot,
        false,
        false,
        true,
    );
    if phone.is_null() || messages.is_null() {
        return json!({"ok":false});
    }
    let requests: Vec<_> = rx.try_iter().collect();
    let shared_queue = requests.iter().any(|r| r["__companion"] == 1)
        && requests.iter().any(|r| r["__companion"] == 2);
    let m = &mut *(GetWindowLongPtrW(messages, GWLP_USERDATA) as *mut Window);
    m.selected = json!({"id":"thread","address":"123","name":"Test"});
    m.view += 1;
    m.draft_version = Some(3);
    m.saved_body.clear();
    set_text(m.recipient, "123");
    set_text(m.composer, "Keep this draft");
    m.pending = 0;
    m.action(SEND);
    let request = rx.try_iter().find(|r| r["method"] == "sms");
    let sent = request.is_some() && m.sending;
    if let Some(request) = request {
        m.receive(&Reply {
            request,
            result: Ok(json!({"state":"submission_unknown"})),
        });
    }
    let uncertain_keeps_text = get_text(m.composer) == "Keep this draft" && !m.sending;
    let request = json!({"method":"rpc","action":"getDraft","device":"test","__generation":"test-session","__view":m.view,"__body":"","data":{"address":"123"}});
    m.receive(&Reply {
        request,
        result: Ok(json!({"version":4,"body":"stale remote draft"})),
    });
    let edits_preserved = get_text(m.composer) == "Keep this draft";
    let mut revoked = snapshot.clone();
    revoked["devices"][0]["disabled"] = json!(["sms"]);
    m.sync(revoked);
    let revoked_clears_history = m.rows.is_empty()
        && m.history.is_empty()
        && m.selected.is_null()
        && get_text(m.composer) == "Keep this draft";
    set_text(m.composer, "Unedited shared draft");
    m.saved_body = "Unedited shared draft".into();
    m.sync(snapshot.clone());
    let shared_draft_cleared = get_text(m.composer).is_empty();
    let mut stable = snapshot.clone();
    stable["devices"][0]["view_generation"] = json!("device-view");
    m.sync(stable.clone());
    m.rows = vec![json!({"id":"kept-thread","address":"123"})];
    m.history = vec![json!({"id":"kept-message","body":"retained"})];
    set_text(m.composer, "Local text stays here");
    let view = m.view;
    ValidateRect(m.hwnd, null());
    ValidateRect(m.device, null());
    for n in 0..50 {
        stable["telemetry"] = json!({"sample":n});
        stable["devices"][0]["state"]["battery"] = json!({"level":n});
        stable["devices"][0]["generation"] = json!(format!("test-session|bluetooth-{n}"));
        m.sync(stable.clone());
    }
    let quiet_snapshots =
        GetUpdateRect(m.hwnd, null_mut(), 0) == 0 && GetUpdateRect(m.device, null_mut(), 0) == 0;
    let secondary_link_preserves_view = m.view == view
        && m.rows.len() == 1
        && m.history.len() == 1
        && get_text(m.composer) == "Local text stays here";
    let p = &mut *(GetWindowLongPtrW(phone, GWLP_USERDATA) as *mut Window);
    p.action(KEYPAD);
    let keypad = IsWindowVisible(p.button_handle(100)) != 0;
    let keypad = keypad || p.section == KEYPAD;
    let mut resize_checks = vec![];
    let draft = get_text(m.composer);
    let history = m.history.clone();
    m.selected = m.rows[0].clone();
    for subscriptions in [0, 2] {
        m.accounts = vec![json!({"id":1,"label":"Personal"}); subscriptions];
        p.accounts = m.accounts.clone();
        for dpi in [96u32, 120, 144, 192] {
            for (width, height) in [(400, 540), (600, 600), (800, 640), (1100, 800)] {
                for state in [&mut *p, &mut *m] {
                    let rect = RECT {
                        left: -16000,
                        top: -16000,
                        right: -16000 + width * dpi as i32 / 96,
                        bottom: -16000 + height * dpi as i32 / 96,
                    };
                    SendMessageW(
                        state.hwnd,
                        WM_DPICHANGED,
                        (dpi as usize) << 16 | dpi as usize,
                        &rect as *const _ as isize,
                    );
                    state.show_detail = true;
                    state.layout();
                    let fits = [state.list, state.search, state.recipient, state.composer]
                        .into_iter()
                        .chain(state.buttons.iter().map(|(_, h)| *h))
                        .all(|h| ui::control_fits(state.hwnd, h, false))
                        && ui::control_fits(state.hwnd, state.device, true)
                        && ui::control_fits(state.hwnd, state.sim, true);
                    let l = state.geometry();
                    resize_checks.push(json!({"app":state.kind.title(),"subscriptions":subscriptions,"dpi":dpi,"width":l.width,"height":l.height,"fits":fits,"single_pane":!l.compact || l.detail_visible && !l.list_visible}));
                }
            }
        }
    }
    SetWindowPos(
        m.hwnd,
        null_mut(),
        -16000,
        -16000,
        m.s(420),
        m.s(560),
        SWP_NOZORDER | SWP_NOACTIVATE,
    );
    m.action(BACK);
    let back_keeps_draft = get_text(m.composer) == draft
        && m.history == history
        && m.geometry().list_visible
        && SendMessageW(m.list, LB_GETCURSEL, 0, 0) == -1;
    SendMessageW(m.list, LB_SETCURSEL, 0, 0);
    SendMessageW(
        m.hwnd,
        WM_COMMAND,
        (LBN_SELCHANGE as usize) << 16 | LIST,
        m.list as isize,
    );
    let reopen_keeps_draft = m.show_detail && get_text(m.composer) == draft && m.history == history;
    m.theme(true);
    m.theme(false);
    let resize_keeps_draft =
        reopen_keeps_draft && get_text(m.composer) == draft && m.history == history;
    let responsive = resize_checks
        .iter()
        .all(|c| c["fits"] == true && c["single_pane"] == true);
    DestroyWindow(phone);
    DestroyWindow(messages);
    json!({"ok":shared_queue&&sent&&uncertain_keeps_text&&edits_preserved&&keypad&&revoked_clears_history&&shared_draft_cleared&&quiet_snapshots&&secondary_link_preserves_view&&responsive&&back_keeps_draft&&resize_keeps_draft,"shared_backend_queue":shared_queue,"sms_submission":sent,"uncertain_retains_text":uncertain_keeps_text,"late_draft_preserves_edits":edits_preserved,"revocation_clears_remote_state":revoked_clears_history,"unedited_shared_draft_cleared":shared_draft_cleared,"quiet_snapshots":quiet_snapshots,"secondary_link_preserves_view":secondary_link_preserves_view,"keypad":keypad,"responsive":responsive,"resize_checks":resize_checks,"back_keeps_draft":back_keeps_draft,"resize_theme_keep_draft":resize_keeps_draft})
}

pub unsafe fn compact_previews(hwnd: HWND, dir: &std::path::Path) {
    let state = &mut *(GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut Window);
    let mut original: RECT = zeroed();
    GetWindowRect(hwnd, &mut original);
    SetWindowPos(
        hwnd,
        null_mut(),
        -16000,
        -16000,
        state.s(420),
        state.s(620),
        SWP_NOZORDER | SWP_NOACTIVATE,
    );
    state.show_detail = false;
    state.layout();
    crate::capture::save(
        hwnd,
        &dir.join(if state.kind == Kind::Phone {
            "phone-list-compact.bmp"
        } else {
            "messages-list-compact.bmp"
        }),
    );
    state.show_detail = true;
    state.layout();
    crate::capture::save(
        hwnd,
        &dir.join(if state.kind == Kind::Phone {
            "phone-compact.bmp"
        } else {
            "messages-compact.bmp"
        }),
    );
    if state.kind == Kind::Phone {
        state.action(KEYPAD);
        crate::capture::save(hwnd, &dir.join("phone-keypad-compact.bmp"));
        state.section = RECENTS;
        state.snapshot["devices"][0]["state"]["call_control"]["phone_state"]["calls"] = json!([{"id":"preview-call","name":"Alex Morgan","state":4,"status":"Active call · Personal SIM","canEnd":true,"canHold":true}]);
        state.layout();
        crate::capture::save(hwnd, &dir.join("phone-call-compact.bmp"));
        state.snapshot["devices"][0]["state"]["call_control"]["phone_state"]["calls"] = json!([]);
        state.demo_data();
    }
    SetWindowPos(
        hwnd,
        null_mut(),
        original.left,
        original.top,
        original.right - original.left,
        original.bottom - original.top,
        SWP_NOZORDER | SWP_NOACTIVATE,
    );
    state.show_detail = false;
    state.layout();
}

fn demo_phone_rows() -> Vec<Value> {
    vec![
        json!({"id":"1","name":"Alex Morgan","number":"+1 415 555 0142","type":2,"starred":true}),
        json!({"id":"2","name":"Jamie Chen","number":"+1 415 555 0186","type":1}),
        json!({"id":"3","name":"Taylor Brooks","number":"+1 415 555 0128","type":3}),
        json!({"id":"4","name":"Sam Rivera","number":"+1 415 555 0163","type":1}),
        json!({"id":"5","name":"Jordan Lee","number":"+1 415 555 0192","type":2}),
    ]
}
fn demo_conversations() -> Vec<Value> {
    vec![
        json!({"id":"1","name":"Alex Morgan","address":"+1 415 555 0142","preview":"Sounds good! See you there.","unread":false}),
        json!({"id":"2","name":"Jamie Chen","address":"+1 415 555 0186","preview":"Thanks for sending that over.","unread":true}),
        json!({"id":"3","name":"Taylor Brooks","address":"+1 415 555 0128","preview":"Did you get a chance to look?"}),
        json!({"id":"4","name":"Sam Rivera","address":"+1 415 555 0163","preview":"Photo walk this weekend?"}),
        json!({"id":"5","name":"Jordan Lee","address":"+1 415 555 0192","preview":"Perfect, thank you!"}),
    ]
}
fn demo_history() -> Vec<Value> {
    vec![
        json!({"id":"1","type":1,"body":"Hey! Are we still meeting for coffee tomorrow?","timestamp":1794720000000i64}),
        json!({"id":"2","type":2,"body":"Absolutely. How does 10:30 sound?","timestamp":1794720060000i64}),
        json!({"id":"3","type":1,"body":"Perfect. The place on Oak Street?","timestamp":1794720120000i64}),
        json!({"id":"4","type":2,"status":0,"body":"Yes! I’ll grab us a table by the window.","timestamp":1794720180000i64}),
        json!({"id":"5","type":1,"body":"Sounds good! See you there.","timestamp":1794720240000i64}),
    ]
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pagination_merges_updates_without_duplicates() {
        let mut rows = vec![json!({"id":"1","body":"old"})];
        merge_items(
            &mut rows,
            vec![json!({"id":"1","body":"new"}), json!({"id":"2"})],
            true,
        );
        assert_eq!(rows.len(), 2);
        assert_eq!(rows[0]["body"], "new");
        merge_items(&mut rows, vec![json!({"id":"3"})], false);
        assert_eq!(rows.len(), 1);
    }
    #[test]
    fn permission_and_android_integration_are_required() {
        let mut d = json!({"links":["lan"],"disabled":[],"capabilities":[{"id":"sms","status":"available"}],"state":{"sms":{"source":"unity_messages","integration_state":"connected","messages_state":{"available":true}}}});
        assert!(is_ready(&d, Kind::Messages));
        d["disabled"] = json!(["sms"]);
        assert!(!is_ready(&d, Kind::Messages));
    }
    #[test]
    fn initials_handle_unicode() {
        assert_eq!(initials("Jamie Chen"), "JC");
        assert_eq!(initials("தமிழ்"), "த");
    }
}
