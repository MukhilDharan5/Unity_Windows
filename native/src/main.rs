#![windows_subsystem = "windows"]
mod alerts;
mod capture;
mod companion;
mod engine;
#[allow(dead_code)]
mod identity;
mod messages;
mod pages;
mod photo;
#[allow(dead_code)]
mod protocol;
mod ui;
use pages::{items, text, Row, PAGES};
use serde_json::{json, Value};
use std::{
    collections::VecDeque,
    mem::{size_of, zeroed},
    path::PathBuf,
    ptr::{null, null_mut},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::{Dwm::*, Gdi::*},
    System::{DataExchange::*, LibraryLoader::*, Memory::*, Threading::*},
    UI::{
        Controls::{Dialogs::*, *},
        HiDpi::*,
        Input::KeyboardAndMouse::*,
        Shell::*,
        WindowsAndMessaging::*,
    },
};

const CLASS: &str = "Unity.Rust.Win32";
const WM_ACTION: u32 = WM_APP + 1;
const WM_TRAY: u32 = WM_APP + 2;
const ID_DEVICE: usize = 100;
const ID_SEARCH: usize = 101;
const ID_TABS: usize = 102;
const ID_TABLE: usize = 103;
const ID_INPUT: usize = 104;
const ID_BODY: usize = 105;
const ID_DETAILS: usize = 106;
const ID_ACTION: usize = 200;
const ID_REFRESH: usize = 300;
const ID_PAIR: usize = 301;
const ID_QUIT: usize = 302;
const ID_THEME: usize = 303;
const ID_CLIPBOARD: usize = 304;
const ID_ADVANCED: usize = 305;
const ID_OPEN: usize = 306;
const ID_NAV: usize = 310;
const ID_MORE_ACTIONS: usize = 311;
const ID_DETAILS_VIEW: usize = 312;
const ID_SETTINGS_SECTION: usize = 320;
const ID_ABOUT: usize = 307;
const ID_HIDE: usize = 308;
const ID_COPY: usize = 309;
const ID_PAGE: usize = 400;
const ID_RUN_COMMAND: usize = 510;
const ID_ADV_FEATURE: usize = 511;
const ID_ADV_ACTION: usize = 512;
const ID_ADV_JSON: usize = 513;

// Win32 MAKEINTRESOURCE: resource IDs are encoded in the pointer value.
fn make_int_resource(id: u16) -> *const u16 {
    id as usize as *const u16
}

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}
unsafe fn set_text(hwnd: HWND, s: &str) {
    if get_text(hwnd) != s {
        SetWindowTextW(hwnd, wide(s).as_ptr());
    }
}
unsafe fn get_text(hwnd: HWND) -> String {
    let n = GetWindowTextLengthW(hwnd).max(0) as usize;
    let mut b = vec![0u16; n + 1];
    let n = GetWindowTextW(hwnd, b.as_mut_ptr(), b.len() as i32);
    String::from_utf16_lossy(&b[..n.max(0) as usize])
}
fn rgb(r: u8, g: u8, b: u8) -> u32 {
    r as u32 | ((g as u32) << 8) | ((b as u32) << 16)
}
fn request(feature: &str, action: &str, data: Value) -> Value {
    json!({"method":"run","feature":feature,"action":action,"data":data})
}
fn rpc(feature: &str, action: &str, data: Value) -> Value {
    json!({"method":"rpc","feature":feature,"action":action,"data":data})
}

struct App {
    hwnd: HWND,
    device: HWND,
    search: HWND,
    tabs: HWND,
    table: HWND,
    row_spacing: HIMAGELIST,
    heading: HWND,
    subtitle: HWND,
    input: HWND,
    body: HWND,
    details: HWND,
    status: HWND,
    input_label: HWND,
    body_label: HWND,
    actions: Vec<HWND>,
    toolbar: Vec<HWND>,
    font: HFONT,
    heading_font: HFONT,
    small_font: HFONT,
    brush: HBRUSH,
    dark: bool,
    dpi: u32,
    overview_details: bool,
    overview_share: bool,
    settings_section: usize,
    page: usize,
    snapshot: Value,
    device_id: String,
    engine: Option<engine::Engine>,
    demo: bool,
    smoke: Option<PathBuf>,
    integration: Option<PathBuf>,
    integration_probes: u8,
    state_dir: PathBuf,
    cache: Vec<Value>,
    rows: Vec<Row>,
    visible: Vec<usize>,
    signature: String,
    selected_data: Value,
    files: Vec<String>,
    send_target: Option<String>,
    activity: VecDeque<String>,
    alerts: alerts::Alerts,
    battery: VecDeque<f64>,
    rebuilding: bool,
    sort_column: Option<usize>,
    sort_descending: bool,
    device_names: String,
    pending: usize,
    tray: NOTIFYICONDATAW,
    exiting: bool,
    thread_id: String,
    conversation: Value,
    sms_pending: bool,
    cursor: Value,
    draft_version: Option<i64>,
    advanced: HWND,
    startup: bool,
    last_incoming_clipboard: Option<String>,
    phone_window: HWND,
    messages_window: HWND,
}
impl App {
    fn new(args: &[String]) -> Self {
        let demo = args.iter().any(|s| s == "--demo") || args.iter().any(|s| s == "--smoke-test");
        let option = |name: &str| args.windows(2).find(|p| p[0] == name).map(|p| p[1].clone());
        let state_dir = option("--state-dir").map(PathBuf::from).unwrap_or_else(|| {
            PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap_or_else(|| ".".into()))
                .join("UnityWindows")
        });
        let dark = std::fs::read_to_string(state_dir.join("native-appearance.txt"))
            .unwrap_or_default()
            .trim()
            == "dark";
        Self {
            hwnd: null_mut(),
            device: null_mut(),
            search: null_mut(),
            tabs: null_mut(),
            table: null_mut(),
            row_spacing: 0,
            heading: null_mut(),
            subtitle: null_mut(),
            input: null_mut(),
            body: null_mut(),
            details: null_mut(),
            status: null_mut(),
            input_label: null_mut(),
            body_label: null_mut(),
            actions: vec![],
            toolbar: vec![],
            font: null_mut(),
            heading_font: null_mut(),
            small_font: null_mut(),
            brush: null_mut(),
            dark,
            dpi: 96,
            overview_details: false,
            overview_share: false,
            settings_section: 0,
            page: option("--page")
                .and_then(|p| PAGES.iter().position(|v| *v == p))
                .unwrap_or_else(|| {
                    match std::env::current_exe()
                        .ok()
                        .and_then(|p| p.file_stem().map(|s| s.to_string_lossy().to_string()))
                        .as_deref()
                    {
                        Some("UnityPhone") => 8,
                        Some("UnityMessages") => 9,
                        _ => 0,
                    }
                }),
            snapshot: if demo { pages::demo() } else { json!({}) },
            device_id: String::new(),
            engine: None,
            demo,
            smoke: option("--smoke-test").map(PathBuf::from),
            integration: option("--integration-test").map(PathBuf::from),
            integration_probes: 0,
            state_dir,
            cache: vec![Value::Null; PAGES.len()],
            rows: vec![],
            visible: vec![],
            signature: String::new(),
            selected_data: Value::Null,
            files: vec![],
            send_target: None,
            activity: VecDeque::new(),
            alerts: alerts::Alerts::default(),
            battery: VecDeque::new(),
            rebuilding: false,
            sort_column: None,
            sort_descending: false,
            device_names: String::new(),
            pending: 0,
            tray: unsafe { zeroed() },
            exiting: false,
            thread_id: String::new(),
            conversation: Value::Null,
            sms_pending: false,
            cursor: Value::Null,
            draft_version: None,
            advanced: null_mut(),
            startup: false,
            last_incoming_clipboard: None,
            phone_window: null_mut(),
            messages_window: null_mut(),
        }
    }
    fn scale(&self, n: i32) -> i32 {
        (n as i64 * self.dpi as i64 / 96) as i32
    }
    fn palette(&self) -> ui::Palette {
        ui::Palette::new(self.dark)
    }
    fn bg(&self) -> u32 {
        self.palette().background
    }
    fn fg(&self) -> u32 {
        self.palette().text
    }
    fn selected_device(&self) -> Value {
        items(&self.snapshot["devices"])
            .into_iter()
            .find(|d| text(d, "id") == self.device_id)
            .unwrap_or(Value::Null)
    }
    fn connected(&self) -> bool {
        !items(&self.selected_device()["links"]).is_empty()
    }
    unsafe fn control(&self, class: &str, title: &str, style: u32, id: usize) -> HWND {
        let h = CreateWindowExW(
            0,
            wide(class).as_ptr(),
            wide(title).as_ptr(),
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
    unsafe fn button(&self, title: &str, id: usize) -> HWND {
        self.control("BUTTON", title, WS_TABSTOP | BS_OWNERDRAW as u32, id)
    }
    unsafe fn create(&mut self) {
        self.dpi = GetDpiForWindow(self.hwnd).max(96);
        self.make_fonts();
        self.device = self.control(
            "COMBOBOX",
            "Choose device",
            WS_TABSTOP | CBS_DROPDOWNLIST as u32 | WS_VSCROLL,
            ID_DEVICE,
        );
        self.search = self.control("EDIT", "", WS_TABSTOP | ES_AUTOHSCROLL as u32, ID_SEARCH);
        SendMessageW(
            self.search,
            EM_SETCUEBANNER,
            0,
            wide("Search this view  ·  Ctrl+F").as_ptr() as isize,
        );
        self.toolbar = vec![
            self.button("Pair device", ID_PAIR),
            self.button("Refresh", ID_REFRESH),
            self.button("Sections", ID_NAV),
            self.button("More", ID_MORE_ACTIONS),
            self.button("General", ID_SETTINGS_SECTION),
            self.button("Features", ID_SETTINGS_SECTION + 1),
            self.button("Advanced", ID_SETTINGS_SECTION + 2),
        ];
        self.tabs = self.control(
            "LISTBOX",
            "Sections",
            WS_TABSTOP
                | WS_VSCROLL
                | LBS_NOTIFY as u32
                | LBS_OWNERDRAWFIXED as u32
                | LBS_HASSTRINGS as u32
                | LBS_NOINTEGRALHEIGHT as u32,
            ID_TABS,
        );
        for title in PAGES {
            SendMessageW(self.tabs, LB_ADDSTRING, 0, wide(title).as_ptr() as isize);
        }
        SendMessageW(self.tabs, LB_SETCURSEL, self.page, 0);
        SendMessageW(self.tabs, LB_SETITEMHEIGHT, 0, self.scale(42) as isize);
        self.heading = self.control("STATIC", PAGES[self.page], 0, 0);
        SendMessageW(self.heading, WM_SETFONT, self.heading_font as usize, 1);
        self.subtitle = self.control("STATIC", "", 0, 0);
        self.table = self.control(
            "SysListView32",
            "Device details",
            WS_TABSTOP | LVS_REPORT | LVS_SHOWSELALWAYS | LVS_SHAREIMAGELISTS,
            ID_TABLE,
        );
        SendMessageW(
            self.table,
            LVM_SETEXTENDEDLISTVIEWSTYLE,
            0,
            (LVS_EX_FULLROWSELECT | LVS_EX_DOUBLEBUFFER | LVS_EX_LABELTIP | LVS_EX_HEADERDRAGDROP)
                as isize,
        );
        self.set_row_spacing();
        self.details = self.control(
            "EDIT",
            "Select a row to see its details.",
            WS_TABSTOP
                | ES_MULTILINE as u32
                | ES_READONLY as u32
                | ES_AUTOVSCROLL as u32
                | WS_VSCROLL,
            ID_DETAILS,
        );
        self.input_label = self.control("STATIC", "", 0, 0);
        self.input = self.control("EDIT", "", WS_TABSTOP | ES_AUTOHSCROLL as u32, ID_INPUT);
        self.body_label = self.control("STATIC", "", 0, 0);
        self.body = self.control(
            "EDIT",
            "",
            WS_TABSTOP
                | ES_MULTILINE as u32
                | ES_AUTOVSCROLL as u32
                | ES_WANTRETURN as u32
                | WS_VSCROLL,
            ID_BODY,
        );
        SendMessageW(self.body, EM_SETLIMITTEXT, 4096, 0);
        self.status = self.control("msctls_statusbar32", "", SBARS_SIZEGRIP, 0);
        self.make_menu();
        self.apply_theme();
        self.update_devices();
        self.navigate(self.page);
        SetTimer(self.hwnd, 1, 150, None);
        DragAcceptFiles(self.hwnd, 1);
        if !self.demo {
            if self.integration.is_none() {
                self.add_tray();
            }
            self.engine = Some(engine::Engine::start(
                self.state_dir.clone(),
                self.integration.is_some(),
            ));
        }
        self.set_status(if self.demo {
            "PREVIEW · Sample data · Network and remote commands disabled"
        } else {
            "Starting local device service…"
        });
    }
    unsafe fn make_fonts(&mut self) {
        for h in [self.font, self.heading_font, self.small_font] {
            if !h.is_null() {
                DeleteObject(h);
            }
        }
        let dpi = self.dpi;
        let create = |size: i32, weight: i32| {
            CreateFontW(
                -(size * dpi as i32 / 96),
                0,
                0,
                0,
                weight,
                0,
                0,
                0,
                DEFAULT_CHARSET as u32,
                OUT_DEFAULT_PRECIS as u32,
                CLIP_DEFAULT_PRECIS as u32,
                CLEARTYPE_QUALITY as u32,
                DEFAULT_PITCH as u32,
                wide("Segoe UI").as_ptr(),
            )
        };
        self.font = create(14, 400);
        self.heading_font = create(23, 600);
        self.small_font = create(12, 400);
    }
    unsafe fn set_row_spacing(&mut self) {
        let next = ImageList_Create(1, self.scale(34), ILC_COLOR32, 1, 1);
        SendMessageW(
            self.table,
            LVM_SETIMAGELIST,
            LVSIL_SMALL as usize,
            next as isize,
        );
        if self.row_spacing != 0 {
            ImageList_Destroy(self.row_spacing);
        }
        self.row_spacing = next;
    }
    unsafe fn make_menu(&self) {
        let bar = CreateMenu();
        for (title, rows) in [
            (
                "&File",
                vec![
                    (ID_REFRESH, "&Refresh\tF5"),
                    (ID_PAIR, "&Pair a device…\tCtrl+P"),
                    (ID_HIDE, "Minimize to &tray"),
                    (ID_QUIT, "E&xit\tCtrl+Q"),
                ],
            ),
            (
                "&Device",
                vec![
                    (ID_OPEN, "&Open selected"),
                    (ID_COPY, "&Copy selected\tCtrl+C"),
                    (ID_PAGE + 8, "Unity &Phone"),
                    (ID_PAGE + 9, "Unity &Messages"),
                ],
            ),
            (
                "&View",
                PAGES
                    .iter()
                    .enumerate()
                    .map(|(i, p)| (ID_PAGE + i, *p))
                    .chain([(ID_THEME, "Toggle light / dark")])
                    .collect(),
            ),
            (
                "&Tools",
                vec![
                    (ID_CLIPBOARD, "Send &clipboard text"),
                    (ID_ADVANCED, "&Command inspector…"),
                ],
            ),
            ("&Help", vec![(ID_ABOUT, "&About Unity")]),
        ] {
            let menu = CreatePopupMenu();
            for (id, label) in rows {
                AppendMenuW(menu, MF_STRING, id, wide(label).as_ptr());
            }
            AppendMenuW(bar, MF_POPUP, menu as usize, wide(title).as_ptr());
        }
        SetMenu(self.hwnd, bar);
    }
    unsafe fn apply_theme(&mut self) {
        companion::theme(self.phone_window, self.dark);
        companion::theme(self.messages_window, self.dark);
        if !self.brush.is_null() {
            DeleteObject(self.brush);
        }
        self.brush = CreateSolidBrush(self.bg());
        let dark: i32 = self.dark as i32;
        DwmSetWindowAttribute(
            self.hwnd,
            DWMWA_USE_IMMERSIVE_DARK_MODE as u32,
            &dark as *const _ as *const _,
            4,
        );
        SetWindowTheme(
            self.table,
            wide(if self.dark {
                "DarkMode_Explorer"
            } else {
                "Explorer"
            })
            .as_ptr(),
            null(),
        );
        SendMessageW(self.table, LVM_SETBKCOLOR, 0, self.bg() as isize);
        SendMessageW(self.table, LVM_SETTEXTBKCOLOR, 0, self.bg() as isize);
        SendMessageW(self.table, LVM_SETTEXTCOLOR, 0, self.fg() as isize);
        for h in [
            self.tabs,
            self.device,
            self.search,
            self.input,
            self.body,
            self.details,
        ] {
            SetWindowTheme(
                h,
                wide(if self.dark {
                    "DarkMode_Explorer"
                } else {
                    "Explorer"
                })
                .as_ptr(),
                null(),
            );
        }
        for h in &self.actions {
            SetWindowTheme(
                *h,
                wide(if self.dark {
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
    unsafe fn place(&self, h: HWND, x: i32, y: i32, w: i32, height: i32) {
        MoveWindow(
            h,
            self.scale(x),
            self.scale(y),
            self.scale(w.max(1)),
            self.scale(height.max(1)),
            1,
        );
    }
    unsafe fn layout(&self) {
        if self.table.is_null() {
            return;
        }
        let mut r: RECT = zeroed();
        GetClientRect(self.hwnd, &mut r);
        let w = r.right * 96 / self.dpi as i32;
        let h = r.bottom * 96 / self.dpi as i32;
        let compact = w < ui::SHELL_BREAKPOINT;
        let sidebar = if compact { 0 } else { ui::SIDEBAR };
        let margin = if compact { 16 } else { 28 };
        let left = sidebar + margin;
        let width = w - left - margin;
        ShowWindow(self.tabs, if compact { SW_HIDE } else { SW_SHOW });
        ShowWindow(self.toolbar[2], if compact { SW_SHOW } else { SW_HIDE });
        if compact {
            self.place(self.toolbar[2], 12, 10, 86, 34);
            self.place(self.device, 110, 14, (w - 235).max(120), 240);
            self.place(self.toolbar[0], w - 112, 10, 100, 34);
        } else {
            self.place(self.device, 16, 60, ui::SIDEBAR - 32, 240);
            let row_height = self.scale(((h - 226) / PAGES.len() as i32).clamp(32, 42));
            if SendMessageW(self.tabs, LB_GETITEMHEIGHT, 0, 0) != row_height as isize {
                SendMessageW(self.tabs, LB_SETITEMHEIGHT, 0, row_height as isize);
            }
            self.place(self.tabs, 8, 108, ui::SIDEBAR - 16, h - 226);
            self.place(self.toolbar[0], 16, h - 96, ui::SIDEBAR - 32, 36);
        }
        let header = if compact { 66 } else { 24 };
        self.place(self.heading, left, header, (width - 96).max(100), 32);
        self.place(self.toolbar[1], w - margin - 78, header - 2, 78, 34);
        let overview = self.page == 0 && !self.overview_details;
        self.place(self.search, left + 12, header + 49, width - 24, 24);
        ShowWindow(self.search, if overview { SW_HIDE } else { SW_SHOW });

        ShowWindow(self.subtitle, SW_HIDE);
        self.place(self.subtitle, left, header + 87, width, 24);
        let metrics = self.page == 0 && (!self.overview_details || h >= 580);
        let y = header + if overview { 58 } else { 92 };
        let y = if metrics { y + 118 } else { y };
        let y = if self.page == 10 { y + 48 } else { y };
        for i in 0..3 {
            self.place(
                self.toolbar[4 + i],
                left + i as i32 * 104,
                header + 88,
                100,
                34,
            );
            ShowWindow(
                self.toolbar[4 + i],
                if self.page == 10 { SW_SHOW } else { SW_HIDE },
            );
        }
        let mut x = left;
        let action_widths: Vec<_> = self
            .actions
            .iter()
            .map(|button| (get_text(*button).chars().count() as i32 * 7 + 28).clamp(80, width))
            .collect();
        let overflow = overview
            || self.page == 10
            || action_widths.iter().sum::<i32>()
                + (self.actions.len().saturating_sub(1) as i32 * 8)
                > width;
        let limit = if overflow {
            w - margin - 120
        } else {
            w - margin
        };
        let mut hidden = false;
        for (i, button) in self.actions.iter().enumerate() {
            let n = get_text(*button).chars().count() as i32;
            let bw = (n * 7 + 28).clamp(80, width);
            let secondary = overview && !matches!(i, 0 | 2)
                || self.page == 10 && get_text(*button) != "Toggle selected";
            let offscreen = hidden || x + bw > limit;
            hidden = hidden || !secondary && offscreen;
            let show = !secondary && !offscreen;
            ShowWindow(*button, if show { SW_SHOW } else { SW_HIDE });
            if show {
                self.place(*button, x, y, action_widths[i], 34);
                x += bw + 8;
            }
        }
        ShowWindow(self.toolbar[3], if overflow { SW_SHOW } else { SW_HIDE });
        self.place(self.toolbar[3], w - margin - 112, y, 112, 34);
        let top = y + 48;
        let p = pages::model(
            self.page,
            &self.snapshot,
            &self.selected_device(),
            &self.cache[self.page],
            &self.files,
        );
        let has_input = !p.input.is_empty() && (!overview || self.overview_share);
        ShowWindow(self.input, if has_input { SW_SHOW } else { SW_HIDE });
        ShowWindow(self.input_label, if has_input { SW_SHOW } else { SW_HIDE });
        let has_details = !self.selected_data.is_null();
        ShowWindow(
            self.details,
            if has_details && !overview {
                SW_SHOW
            } else {
                SW_HIDE
            },
        );
        ShowWindow(self.table, if overview { SW_HIDE } else { SW_SHOW });
        let extra = if !p.body.is_empty() {
            132
        } else if has_input {
            66
        } else {
            0
        };
        let details_height = if !has_details {
            0
        } else if h < 650 {
            36
        } else {
            62
        };
        let bottom = h - 32 - extra;
        let table_height = (bottom - top - details_height - 16).max(44);
        self.place(self.table, left, top, width, table_height);
        let total = p.columns.iter().map(|(_, w)| *w).sum::<i32>().max(1);
        for (i, (_, cw)) in p.columns.iter().enumerate() {
            SendMessageW(
                self.table,
                LVM_SETCOLUMNWIDTH,
                i,
                self.scale(((width - 22) * cw / total).max(64)) as isize,
            );
        }
        self.place(
            self.details,
            left,
            top + table_height + 10,
            width,
            details_height,
        );
        self.place(self.input_label, left, bottom + 1, width, 18);
        self.place(self.input, left + 12, bottom + 27, width - 24, 24);
        self.place(self.body_label, left, bottom + 59, width, 18);
        self.place(self.body, left + 12, bottom + 83, width - 24, 30);
        if overview && self.overview_share {
            self.place(self.input_label, left, top + 16, width, 18);
            self.place(self.input, left + 12, top + 43, width - 24, 24);
        }
        SendMessageW(self.status, WM_SIZE, 0, 0);
        let parts = [-1];
        SendMessageW(self.status, SB_SETPARTS, 1, parts.as_ptr() as isize);
        InvalidateRect(self.hwnd, null(), 0);
    }

    unsafe fn navigate(&mut self, page: usize) {
        if page >= PAGES.len() {
            return;
        }
        if self.page == 9 && page == 9 && (self.sms_pending || !get_text(self.body).is_empty()) {
            return;
        }
        if self.page == 9 && page != 9 && self.sms_pending {
            self.set_status("Wait for the current SMS submission to finish");
            SendMessageW(self.tabs, LB_SETCURSEL, self.page, 0);
            return;
        }
        if self.page==9 && page!=9 && !get_text(self.body).is_empty() && !self.confirm("Leave this draft?","The text in the editor has not been saved automatically. Leave this view and discard it?") {SendMessageW(self.tabs,LB_SETCURSEL,self.page,0);return;}
        if self.page == 9 && page != 9 {
            self.thread_id.clear();
            self.conversation = Value::Null;
            self.draft_version = None;
        }
        self.page = page;
        self.selected_data = Value::Null;
        self.sort_column = None;
        self.signature.clear();
        set_text(self.search, "");
        set_text(self.input, "");
        set_text(self.body, "");
        SendMessageW(self.tabs, LB_SETCURSEL, page, 0);
        set_text(self.heading, PAGES[page]);
        let p = pages::model(
            page,
            &self.snapshot,
            &self.selected_device(),
            &self.cache[page],
            &self.files,
        );
        set_text(self.subtitle, &p.subtitle);
        set_text(self.input_label, p.input);
        set_text(self.body_label, p.body);
        for h in self.actions.drain(..) {
            DestroyWindow(h);
        }
        for (i, label) in p.actions.iter().enumerate() {
            self.actions.push(self.button(label, ID_ACTION + i));
        }
        ShowWindow(
            self.input,
            if p.input.is_empty() { SW_HIDE } else { SW_SHOW },
        );
        ShowWindow(
            self.input_label,
            if p.input.is_empty() { SW_HIDE } else { SW_SHOW },
        );
        ShowWindow(self.body, if p.body.is_empty() { SW_HIDE } else { SW_SHOW });
        ShowWindow(
            self.body_label,
            if p.body.is_empty() { SW_HIDE } else { SW_SHOW },
        );
        set_text(
            self.details,
            if self.page == 10 {
                "On Android, open Settings → Computer connection. Enter this computer's address, TCP port, and complete fingerprint. Choose Pair device here, connect from Android, then select the pending request and approve it."
            } else {
                "Select a row to see details. Double-click to open, or use the actions above."
            },
        );
        self.rebuild_table(true);
        self.apply_theme();
        self.layout();
        self.enable_actions();
        if matches!(page, 1 | 3 | 8 | 9) && !self.demo && self.connected() {
            self.refresh();
        }
    }
    unsafe fn update_devices(&mut self) {
        let ds = items(&self.snapshot["devices"]);
        let signature = ds
            .iter()
            .map(|d| format!("{}{}", text(d, "id"), text(d, "name")))
            .collect::<Vec<_>>()
            .join("|");
        if signature == self.device_names && !self.device_names.is_empty() {
            return;
        }
        self.device_names = signature;
        self.rebuilding = true;
        SendMessageW(self.device, CB_RESETCONTENT, 0, 0);
        let mut selected = 0;
        if ds.is_empty() {
            SendMessageW(
                self.device,
                CB_ADDSTRING,
                0,
                wide("No paired device · Pair device to begin").as_ptr() as isize,
            );
            self.device_id.clear();
        }
        for (i, d) in ds.iter().enumerate() {
            SendMessageW(
                self.device,
                CB_ADDSTRING,
                0,
                wide(&text(d, "name")).as_ptr() as isize,
            );
            if text(d, "id") == self.device_id {
                selected = i;
            }
        }
        if let Some(d) = ds.get(selected) {
            self.device_id = text(d, "id");
        }
        SendMessageW(self.device, CB_SETCURSEL, selected, 0);
        self.rebuilding = false;
    }
    unsafe fn rebuild_table(&mut self, columns: bool) {
        if self.table.is_null() {
            return;
        }
        let mut p = pages::model(
            self.page,
            &self.snapshot,
            &self.selected_device(),
            &self.cache[self.page],
            &self.files,
        );
        if self.page == 10 {
            p.rows.retain(|r| {
                !r.data["pending"].is_null()
                    || match self.settings_section {
                        0 => matches!(
                            r.data["setting"].as_str(),
                            Some("appearance" | "startup" | "firefox")
                        ),
                        1 => !r.data["policy"].is_null(),
                        _ => {
                            r.data["policy"].is_null()
                                && !matches!(
                                    r.data["setting"].as_str(),
                                    Some("appearance" | "startup" | "firefox")
                                )
                        }
                    }
            });
        }
        let query = get_text(self.search).to_lowercase();
        if let Some(column) = self.sort_column {
            p.rows.sort_by(|a, b| {
                let order = a.cells.get(column).cmp(&b.cells.get(column));
                if self.sort_descending {
                    order.reverse()
                } else {
                    order
                }
            });
        }
        let signature = format!("{:?}{}", p.rows, query);
        if signature == self.signature && !columns {
            return;
        }
        self.signature = signature;
        self.rebuilding = true;
        let selected_id = self.selected_data.clone();
        let top_index = SendMessageW(self.table, LVM_GETTOPINDEX, 0, 0).max(0) as usize;
        SendMessageW(self.table, WM_SETREDRAW, 0, 0);
        SendMessageW(self.table, LVM_DELETEALLITEMS, 0, 0);
        if columns {
            while SendMessageW(self.table, LVM_DELETECOLUMN, 0, 0) != 0 {}
            for (i, (name, width)) in p.columns.iter().enumerate() {
                let t = wide(name);
                let col = LVCOLUMNW {
                    mask: LVCF_TEXT | LVCF_WIDTH | LVCF_FMT,
                    fmt: LVCFMT_LEFT,
                    cx: self.scale(*width),
                    pszText: t.as_ptr() as *mut _,
                    ..zeroed()
                };
                SendMessageW(self.table, LVM_INSERTCOLUMNW, i, &col as *const _ as isize);
            }
        }
        self.rows = p.rows;
        self.visible.clear();
        for (source, row) in self.rows.iter().enumerate() {
            if !query.is_empty() && !row.cells.iter().any(|s| s.to_lowercase().contains(&query)) {
                continue;
            }
            let index = self.visible.len();
            self.visible.push(source);
            for (column, value) in row.cells.iter().enumerate() {
                let t = wide(value);
                let item = LVITEMW {
                    mask: LVIF_TEXT,
                    iItem: index as i32,
                    iSubItem: column as i32,
                    pszText: t.as_ptr() as *mut _,
                    ..zeroed()
                };
                SendMessageW(
                    self.table,
                    if column == 0 {
                        LVM_INSERTITEMW
                    } else {
                        LVM_SETITEMW
                    },
                    0,
                    &item as *const _ as isize,
                );
            }
            if row.data == selected_id && !selected_id.is_null() {
                let item = LVITEMW {
                    stateMask: LVIS_SELECTED | LVIS_FOCUSED,
                    state: LVIS_SELECTED | LVIS_FOCUSED,
                    ..zeroed()
                };
                SendMessageW(
                    self.table,
                    LVM_SETITEMSTATE,
                    index,
                    &item as *const _ as isize,
                );
            }
        }
        if !columns && !self.visible.is_empty() && top_index > 0 {
            let top = top_index.min(self.visible.len() - 1);
            SendMessageW(
                self.table,
                LVM_SCROLL,
                0,
                self.scale(34) as isize * top as isize,
            );
        }
        SendMessageW(self.table, WM_SETREDRAW, 1, 0);
        InvalidateRect(self.table, null(), 0);
        self.rebuilding = false;
        self.update_status();
    }
    unsafe fn set_status(&self, message: &str) {
        if message.is_empty()
            || message == text(&self.snapshot, "status")
            || message.starts_with("PREVIEW")
            || message == "Starting local device service…"
        {
            ShowWindow(self.status, SW_HIDE);
            return;
        }
        SendMessageW(self.status, SB_SETTEXTW, 0, wide(message).as_ptr() as isize);
        ShowWindow(self.status, SW_SHOW);
    }
    unsafe fn update_status(&self) {}
    unsafe fn enable_actions(&self) {
        let p = pages::model(
            self.page,
            &self.snapshot,
            &self.selected_device(),
            &self.cache[self.page],
            &self.files,
        );
        for (h, label) in self.actions.iter().zip(p.actions.iter()) {
            let local = matches!(
                *label,
                "Choose files…" | "Received folder" | "Copy fingerprint" | "Register extension"
            ) || self.page == 10;
            let enable = if self.demo {
                local
                    && !matches!(
                        *label,
                        "Approve" | "Decline" | "Disconnect" | "Unpair" | "Pair a device"
                    )
            } else {
                local || self.connected() || self.page == 4 || self.page == 7
            };
            EnableWindow(*h, enable as i32);
        }
        EnableWindow(self.toolbar[0], (!self.demo) as i32);
    }
    unsafe fn send(&mut self, mut req: Value) {
        if self.demo {
            self.set_status("Preview · remote commands are disabled");
            return;
        }
        if self.pending >= 8 {
            self.set_status("Wait for the current operations to finish");
            return;
        }
        if req["device"].is_null() {
            req["device"] = json!(self.device_id);
        }
        req["__generation"] = self.selected_device()["generation"].clone();
        req["__page"] = json!(self.page);
        if text(&req, "method") == "rpc" && text(&req, "action") == "getDraft" {
            req["__body"] = json!(get_text(self.body));
        }
        if text(&req, "method") == "snapshot" {
            req["__explicit"] = json!(true);
        }
        if let Some(engine) = &self.engine {
            if engine.tx.send(req).is_ok() {
                self.pending += 1;
                self.set_status("Working…");
            }
        }
    }
    unsafe fn poll(&mut self) {
        let replies: Vec<_> = self
            .engine
            .as_ref()
            .map(|e| e.rx.try_iter().collect())
            .unwrap_or_default();
        for reply in replies {
            if let Some(kind) = reply.request["__companion"].as_u64() {
                if reply.request["__probe"] == true && self.integration.is_some() {
                    self.integration_probes |= kind as u8;
                    if !matches!(&reply.result,Ok(data)if data["fingerprint"].as_str().map(|s|s.len())==Some(64))
                    {
                        self.integration_probes |= 8;
                    }
                    if self.integration_probes & 3 == 3 {
                        let report = json!({"ok":self.integration_probes&8==0,"engine_started":true,"companions_shared":true,"initial_page":self.page,"automation":self.snapshot["automation"],"port":self.snapshot["port"],"devices":self.snapshot["devices"],"winui":false});
                        if let Some(path) = self.integration.take() {
                            let _ = std::fs::write(
                                path,
                                serde_json::to_string_pretty(&report).unwrap(),
                            );
                        }
                        self.exiting = true;
                        DestroyWindow(self.hwnd);
                        return;
                    }
                    continue;
                }
                companion::receive(
                    if kind == 1 {
                        self.phone_window
                    } else {
                        self.messages_window
                    },
                    &reply,
                );
                continue;
            }
            let method = text(&reply.request, "method");
            if method == "sms" {
                self.sms_pending = false;
            }
            if method != "snapshot" || reply.request["__explicit"] == true {
                self.pending = self.pending.saturating_sub(1);
            }
            match reply.result {
                Ok(data) => {
                    if method == "snapshot" {
                        let previous_device = self.selected_device();
                        let previous_generation = pages::view_generation(&previous_device);
                        self.snapshot = data;
                        companion::sync(self.phone_window, &self.snapshot);
                        companion::sync(self.messages_window, &self.snapshot);
                        if !self.demo && self.integration.is_none() {
                            for (title, body) in self.alerts.update(&self.snapshot["devices"]) {
                                self.notify(&title, &body);
                            }
                        }
                        self.update_devices();
                        if previous_generation != pages::view_generation(&self.selected_device()) {
                            self.cache = vec![Value::Null; PAGES.len()];
                            self.selected_data = Value::Null;
                            self.thread_id.clear();
                            self.conversation = Value::Null;
                            self.draft_version = None;
                            self.send_target = None;
                            self.last_incoming_clipboard = None;
                            set_text(self.details,"The phone connection changed. Refresh this view before continuing.");
                        }
                        self.sync_incoming_clipboard();
                        if self.integration.is_some() && self.integration_probes == 0 {
                            self.integration_probes = 4;
                            self.open_companion(companion::Kind::Phone, true);
                            self.open_companion(companion::Kind::Messages, true);
                            companion::probe(self.phone_window);
                            companion::probe(self.messages_window);
                        }
                        if let Some(level) =
                            self.selected_device()["state"]["battery"]["level"].as_f64()
                        {
                            self.battery.push_back(level);
                            while self.battery.len() > 60 {
                                self.battery.pop_front();
                            }
                        }
                        let error = text(&self.snapshot, "error");
                        if !error.is_empty() && !self.connected() {
                            self.set_status(&error);
                        } else if self.activity.is_empty() {
                            self.set_status(&text(&self.snapshot, "status"));
                        }
                        self.rebuild_table(false);
                        self.enable_actions();
                        let device = self.selected_device();
                        if json!([
                            previous_device["id"],
                            previous_device["name"],
                            previous_device["links"],
                            previous_device["state"]["battery"],
                            previous_device["state"]["network"]
                        ]) != json!([
                            device["id"],
                            device["name"],
                            device["links"],
                            device["state"]["battery"],
                            device["state"]["network"]
                        ]) {
                            InvalidateRect(self.hwnd, null(), 0);
                        }
                    } else {
                        let page =
                            reply.request["__page"].as_u64().unwrap_or(self.page as u64) as usize;
                        if text(&reply.request, "device") == self.device_id && page < PAGES.len() {
                            if method == "rpc"
                                && text(&reply.request, "action") == "listMessages"
                                && text(&reply.request["data"], "threadId") != self.thread_id
                            {
                                continue;
                            }
                            if (method == "rpc"
                                && matches!(
                                    text(&reply.request, "action").as_str(),
                                    "listConversations"
                                        | "listMessages"
                                        | "getRecentCalls"
                                        | "getContacts"
                                        | "getFavoriteContacts"
                                        | "searchContacts"
                                        | "searchMessages"
                                ))
                                || method == "bluetooth_phones"
                                || (method == "run"
                                    && text(&reply.request, "action") == "list"
                                    && matches!(
                                        text(&reply.request, "feature").as_str(),
                                        "photos" | "browsing"
                                    ))
                            {
                                self.cursor = if data["nextCursor"].is_null() {
                                    data["cursor"].clone()
                                } else {
                                    data["nextCursor"].clone()
                                };
                                let mut updated = data.clone();
                                if !reply.request["data"]["cursor"].is_null()
                                    && data["items"].is_array()
                                {
                                    let mut combined = items(&self.cache[page]["items"]);
                                    for item in items(&data["items"]) {
                                        combined.retain(|old| old["id"] != item["id"]);
                                        combined.push(item);
                                    }
                                    updated["items"] = json!(combined);
                                }
                                self.cache[page] = updated;
                                if page == self.page {
                                    self.rebuild_table(false);
                                }
                            }
                            if method == "send" {
                                let path = text(&reply.request, "path");
                                self.files.retain(|p| *p != path);
                                self.rebuild_table(false);
                                if self.send_target.as_deref() == Some(&self.device_id) {
                                    if let Some(path) = self.files.first().cloned() {
                                        self.send(json!({"method":"send","path":path}));
                                    } else {
                                        self.send_target = None;
                                    }
                                } else {
                                    self.send_target = None;
                                }
                            }
                            if method == "original" {
                                self.set_status(&format!(
                                    "Original saved: {}",
                                    text(&data, "path")
                                ));
                            }
                            if method == "run"
                                && text(&reply.request, "feature") == "photos"
                                && text(&reply.request, "action") == "preview"
                            {
                                if self.page == 3
                                    && reply.request["data"]["id"] == self.selected_data["id"]
                                {
                                    if let Err(e) = photo::show(self.hwnd, &data["preview"]) {
                                        self.log(&e);
                                    }
                                }
                                continue;
                            }
                            if method == "rpc"
                                && text(&reply.request, "action") == "getDraft"
                                && self.page == 9
                                && messages::draft_is_current(
                                    &reply.request,
                                    &get_text(self.input),
                                    &get_text(self.body),
                                )
                            {
                                self.draft_version = data["version"].as_i64();
                                set_text(self.body, &text(&data, "body"));
                            }
                            if method == "rpc"
                                && text(&reply.request, "action") == "setDraft"
                                && self.page == 9
                                && text(&reply.request["data"], "address") == get_text(self.input)
                            {
                                self.draft_version = data["version"].as_i64();
                                self.log(
                                    if text(&reply.request["data"], "body") == get_text(self.body) {
                                        "Draft saved to your phone."
                                    } else {
                                        "Earlier draft saved; current edits are not yet saved."
                                    },
                                );
                                continue;
                            }
                            if method == "sms" {
                                if !messages::submitted(&data) {
                                    self.log("Submission could not be confirmed. Your text is preserved; check the phone before retrying.");
                                    continue;
                                }
                                if self.page == 9
                                    && text(&reply.request["data"], "address")
                                        == get_text(self.input)
                                    && text(&reply.request["data"], "body") == get_text(self.body)
                                {
                                    set_text(self.body, "");
                                    self.draft_version = None;
                                }
                                self.log("Submitted to Android; delivery depends on your carrier.");
                                continue;
                            }
                            if method == "rpc"
                                && text(&reply.request, "action") == "resolveConversation"
                                && self.page == 9
                                && text(&reply.request["data"], "address") == get_text(self.input)
                            {
                                self.conversation = data.clone();
                                self.thread_id = text(&data, "id");
                                self.draft_version = None;
                                let normalized = text(&data, "address");
                                if !normalized.is_empty() {
                                    set_text(self.input, &normalized);
                                }
                                let address = get_text(self.input);
                                self.send(rpc("sms", "getDraft", json!({"address":address})));
                                if !self.thread_id.is_empty() {
                                    self.send(rpc(
                                        "sms",
                                        "listMessages",
                                        json!({"threadId":self.thread_id,"limit":60}),
                                    ));
                                }
                            }
                            if method == "rpc"
                                && text(&reply.request, "action") == "deleteConversation"
                                && self.page == 9
                            {
                                self.thread_id.clear();
                                self.conversation = Value::Null;
                                self.draft_version = None;
                                self.send(rpc("sms", "listConversations", json!({"limit":60})));
                            }
                            if reply.request["__inspector"] == true {
                                set_text(
                                    self.details,
                                    &serde_json::to_string_pretty(&data)
                                        .unwrap_or_default()
                                        .replace('\n', "\r\n"),
                                );
                            }
                        }
                        self.log(&format!(
                            "Completed: {} {}",
                            method,
                            text(&reply.request, "action")
                        ));
                        if let Some(e) = &self.engine {
                            let _ = e.tx.send(json!({"method":"snapshot"}));
                        }
                    }
                }
                Err(error) => {
                    if method == "send" {
                        self.send_target = None;
                    }
                    self.log(&format!("Could not complete action: {error}"));
                    if method == "engine_error" {
                        self.sms_pending = false;
                        self.snapshot = json!({"devices":[],"error":error});
                        companion::sync(self.phone_window, &self.snapshot);
                        companion::sync(self.messages_window, &self.snapshot);
                        self.pending = 0;
                        self.send_target = None;
                        self.cache = vec![Value::Null; PAGES.len()];
                        self.selected_data = Value::Null;
                        self.update_devices();
                        self.rebuild_table(false);
                        self.enable_actions();
                        self.set_status(&error);
                    }
                }
            }
        }
    }
    unsafe fn log(&mut self, message: &str) {
        self.activity.push_front(message.into());
        while self.activity.len() > 40 {
            self.activity.pop_back();
        }
        self.set_status(message);
    }
    unsafe fn select_row(&mut self) {
        let index = SendMessageW(
            self.table,
            LVM_GETNEXTITEM,
            usize::MAX,
            LVNI_SELECTED as isize,
        );
        if index < 0 {
            return;
        }
        if let Some(row) = self
            .visible
            .get(index as usize)
            .and_then(|i| self.rows.get(*i))
            .cloned()
        {
            self.selected_data = row.data.clone();
            let details = row.cells.join("\r\n");
            set_text(self.details, &details);
            self.layout();
            if self.page == 8 {
                let number = text(&row.data, "number");
                if !number.is_empty() {
                    set_text(self.input, &number);
                }
            }
            if self.page == 9 {
                let address = text(&row.data, "address");
                if !address.is_empty() {
                    set_text(self.input, &address);
                }
            }
        }
    }
    unsafe fn refresh(&mut self) {
        let req = match self.page {
            1 => request("notifications", "list", json!({})),
            3 => request("photos", "list", json!({})),
            4 => json!({"method":"bluetooth_phones"}),
            5 => request("media", "refresh", json!({})),
            8 => rpc("call_control", "getRecentCalls", json!({"limit":60})),
            9 => rpc("sms", "listConversations", json!({"limit":60})),
            _ => json!({"method":"snapshot"}),
        };
        self.send(req);
    }
    unsafe fn require_row(&self) -> bool {
        if self.selected_data.is_null() {
            self.set_status("Select a row first");
            false
        } else {
            true
        }
    }
    unsafe fn confirm(&self, title: &str, message: &str) -> bool {
        MessageBoxW(
            self.hwnd,
            wide(message).as_ptr(),
            wide(title).as_ptr(),
            MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2,
        ) == IDYES
    }
    unsafe fn action(&mut self, index: usize) {
        let p = pages::model(
            self.page,
            &self.snapshot,
            &self.selected_device(),
            &self.cache[self.page],
            &self.files,
        );
        let Some(label) = p.actions.get(index) else {
            return;
        };
        let d = self.selected_data.clone();
        let input = get_text(self.input);
        let command = match (self.page, *label) {
            (0, "Find phone") => Some(request("find", "ring", json!({}))),
            (0, "Stop ringing") => Some(request("find", "stop", json!({}))),
            (0, "Share URL") => {
                if !self.overview_share {
                    self.overview_share = true;
                    set_text(self.actions[2], "Send link");
                    self.layout();
                    SetFocus(self.input);
                    return;
                }
                if !(input.starts_with("https://") || input.starts_with("http://")) {
                    self.set_status("Enter a complete http:// or https:// web address");
                    return;
                }
                Some(request("urls", "open", json!({"url":input})))
            }
            (_, "Copy fingerprint") => {
                self.copy(&text(&self.snapshot, "fingerprint"));
                None
            }
            (1, "Refresh") | (3, "Refresh") | (4, "Refresh") | (5, "Refresh") => {
                self.refresh();
                None
            }
            (1, "Dismiss") => {
                if self.require_row() {
                    Some(request("notifications", "dismiss", json!({"id":d["id"]})))
                } else {
                    None
                }
            }
            (1, "Reply") | (1, "Run action") => {
                let reply = *label == "Reply";
                let a = items(&d["actions"])
                    .into_iter()
                    .find(|a| (a["reply"] == true) == reply);
                if let Some(a) = a {
                    Some(request(
                        "notification_actions",
                        if reply { "reply" } else { "invoke" },
                        json!({"id":d["id"],"action":a["id"],"text":input}),
                    ))
                } else {
                    self.set_status("The selected notification has no matching action");
                    None
                }
            }
            (2, "Choose files…") => {
                self.choose_files();
                None
            }
            (2, "Send selected") => {
                if self.send_target.is_some() {
                    self.set_status("The selected files are already being sent");
                    return;
                }
                if let Some(path) = self.files.first().cloned() {
                    self.send_target = Some(self.device_id.clone());
                    self.send(json!({"method":"send","path":path}));
                } else {
                    self.set_status("Choose files or drop them into this window first");
                }
                None
            }
            (2, "Browse phone") => Some(request("browsing", "list", json!({"id":""}))),
            (2, "Open / download") => {
                if self.require_row() {
                    Some(request(
                        "browsing",
                        if d["directory"] == true {
                            "list"
                        } else {
                            "get"
                        },
                        json!({"id":d["id"]}),
                    ))
                } else {
                    None
                }
            }
            (_, "Received folder") => {
                let folder = self.state_dir.join("Received");
                if !self.demo {
                    let _ = std::fs::create_dir_all(&folder);
                }
                self.open_path(&folder.to_string_lossy());
                None
            }
            (3, "Download original") => {
                if self.require_row() {
                    Some(json!({"method":"original","data":{"id":d["id"]}}))
                } else {
                    None
                }
            }
            (3, "Preview") => {
                if self.require_row() {
                    Some(request(
                        "photos",
                        "preview",
                        json!({"id":d["id"],"edge":320}),
                    ))
                } else {
                    None
                }
            }
            (4, "Hotspot on") | (4, "Hotspot off") => Some(request(
                "samsung_routines",
                if *label == "Hotspot on" {
                    "hotspot_on"
                } else {
                    "hotspot_off"
                },
                json!({}),
            )),
            (4, "Connect audio") => {
                if self.require_row() {
                    Some(json!({"method":"bluetooth_audio","data":{"id":d["id"]}}))
                } else {
                    None
                }
            }
            (4, "Disconnect audio") => {
                Some(json!({"method":"bluetooth_audio","data":{"disconnect":true}}))
            }
            (4, "Restart Bluetooth") => Some(json!({"method":"bluetooth_restart"})),
            (4, "Disconnect device") => {
                let address = text(&d, "address");
                if address.is_empty() {
                    self.set_status("Select a phone Bluetooth device first");
                    None
                } else {
                    Some(request(
                        "samsung_routines",
                        "disconnect_bluetooth_device",
                        json!({"address":address}),
                    ))
                }
            }
            (4, "Tethering settings") => Some(request("hotspot", "request_settings", json!({}))),
            (5, "Set volume") => match input.parse::<u32>() {
                Ok(v) if v <= 100 => Some(request(
                    "sound",
                    "volume",
                    json!({"source":"phone","volume":v}),
                )),
                _ => {
                    self.set_status("Enter a volume from 0 to 100");
                    None
                }
            },
            (5, action) => {
                if !self.require_row() {
                    return;
                }
                let mut data = json!({"session":d["session"],"track_id":d["track_id"]});
                if action == "Seek" {
                    match input.parse::<u64>() {
                        Ok(n) => data["position"] = json!(n),
                        Err(_) => {
                            self.set_status("Enter a position in milliseconds");
                            return;
                        }
                    }
                }
                Some(if d["origin"] == "desktop" {
                    json!({"method":"desktop_media","action":action.to_lowercase(),"data":data})
                } else {
                    request("media", &action.to_lowercase(), data)
                })
            }
            (6, "Phone screen") => Some(request("scrcpy", "start", json!({"control":true}))),
            (6, "Stop screen") => Some(request("scrcpy", "stop", json!({}))),
            (6, "Share Windows") => {
                let display = text(&d, "display");
                let title = if display.is_empty() {
                    "the primary display".to_owned()
                } else {
                    display.clone()
                };
                if self.confirm("Share this Windows display?",&format!("Allow the selected phone to view {title} and use your mouse and keyboard? Stop sharing from this window at any time.")){Some(json!({"method":"share","data":{"source":"desktop","approved":true,"control":true,"display":display}}))}else{None}
            }
            (6, "Stop sharing") => Some(request("screen", "stop", json!({}))),
            (6, "Stream PC audio") => Some(request("audio", "start", json!({"source":"desktop"}))),
            (6, "Play phone audio") => Some(request("audio", "start", json!({"source":"phone"}))),
            (6, "Stop audio") => Some(request("audio", "stop", json!({}))),
            (6, "Send text") => Some(request("remote_input", "text", json!({"text":input}))),
            (6, "Lock phone") => {
                if self.confirm("Lock phone?", "Lock the selected phone now?") {
                    Some(request("lock", "lock", json!({})))
                } else {
                    None
                }
            }
            (6, "Normal") | (6, "Vibrate") | (6, "Silent") | (6, "DND on") | (6, "DND off") => {
                Some(request(
                    "ringer",
                    "set",
                    json!({"mode":match *label{"Normal"=>"normal","Vibrate"=>"vibrate","Silent"=>"silent","DND on"=>"dnd",_=>"off"}}),
                ))
            }
            (7, "Toggle integration") => Some(
                json!({"method":"setting","feature":"firefox","data":{"enabled":self.snapshot["firefox"]["enabled"]!=true}}),
            ),
            (7, "Restore selected") => {
                if self.require_row() {
                    Some(json!({"method":"firefox_restore","data":{"profile":d["id"]}}))
                } else {
                    None
                }
            }
            (7, "Register extension") => {
                self.set_status("Run register-firefox.ps1 from the portable application directory, then enable Session Continuity in Firefox.");
                None
            }
            (8, "Recents") => Some(rpc("call_control", "getRecentCalls", json!({"limit":60}))),
            (8, "Contacts") => Some(rpc("call_control", "getContacts", json!({"limit":100}))),
            (8, "Favorites") => Some(rpc(
                "call_control",
                "getFavoriteContacts",
                json!({"limit":100}),
            )),
            (8, "Search contacts") => Some(rpc(
                "call_control",
                "searchContacts",
                json!({"query":input,"limit":40}),
            )),
            (8, "Favorite / unstar") => {
                if self.require_row() {
                    Some(rpc(
                        "call_control",
                        "setContactFavorite",
                        json!({"contactId":d["id"],"starred":d["starred"]!=true}),
                    ))
                } else {
                    None
                }
            }
            (8, "Edit on phone") => {
                if self.require_row() {
                    Some(rpc(
                        "call_control",
                        "editContactOnPhone",
                        json!({"contactId":d["id"]}),
                    ))
                } else {
                    None
                }
            }
            (8, "Message") => {
                self.navigate(9);
                set_text(self.input, &input);
                None
            }
            (8, "Call") => {
                if input.trim().is_empty() {
                    self.set_status("Enter a number or select a contact");
                    None
                } else {
                    Some(rpc("call_control", "placeCall", json!({"number":input})))
                }
            }
            (8, "Answer") | (8, "End call") | (8, "Hold / resume") => {
                if !self.require_row() {
                    return;
                }
                let method = if *label == "Answer" {
                    "answerCall"
                } else if *label == "End call" {
                    "endCall"
                } else if d["canResume"] == true {
                    "resumeCall"
                } else {
                    "holdCall"
                };
                Some(rpc("call_control", method, json!({"callId":d["id"]})))
            }
            (8, "Reject call") => {
                if self.require_row() {
                    Some(rpc("call_control", "rejectCall", json!({"callId":d["id"]})))
                } else {
                    None
                }
            }
            (8, "Mute / unmute") => Some(rpc(
                "call_control",
                "setMuted",
                json!({"enabled":self.selected_device()["state"]["call_control"]["phone_state"]["muted"]!=true}),
            )),
            (9, "Inbox") => {
                if self.sms_pending {
                    self.set_status("Wait for SMS submission to finish");
                    return;
                }
                if !get_text(self.body).is_empty()
                    && !self.confirm(
                        "Leave this draft?",
                        "Leave the current draft without saving the text in the editor?",
                    )
                {
                    return;
                }
                set_text(self.body, "");
                self.thread_id.clear();
                self.conversation = Value::Null;
                self.draft_version = None;
                Some(rpc("sms", "listConversations", json!({"limit":60})))
            }
            (9, "Open thread") => {
                if !self.require_row() {
                    return;
                }
                if !self.thread_id.is_empty() {
                    self.set_status("Return to the inbox to select another conversation");
                    return;
                }
                if self.sms_pending {
                    self.set_status("Wait for SMS submission to finish");
                    return;
                }
                if !get_text(self.body).is_empty()
                    && !self.confirm(
                        "Leave this draft?",
                        "Leave the current draft without saving the text in the editor?",
                    )
                {
                    return;
                }
                set_text(self.body, "");
                self.conversation = d.clone();
                self.thread_id = if text(&d, "threadId").is_empty() {
                    text(&d, "id")
                } else {
                    text(&d, "threadId")
                };
                self.conversation["id"] = json!(self.thread_id);
                let address = text(&d, "address");
                if address.is_empty() {
                    self.set_status("The selected conversation has no recipient");
                    return;
                }
                set_text(self.input, &address);
                self.draft_version = None;
                self.send(rpc("sms", "getDraft", json!({"address":address})));
                Some(rpc(
                    "sms",
                    "listMessages",
                    json!({"threadId":self.thread_id,"limit":60}),
                ))
            }
            (9, "New message") => {
                if self.sms_pending {
                    self.set_status("Wait for SMS submission to finish");
                    return;
                }
                if input.trim().is_empty() {
                    self.set_status("Enter a recipient phone number");
                    return;
                }
                if !get_text(self.body).is_empty()
                    && !self.confirm(
                        "Leave this draft?",
                        "Leave the current draft without saving the text in the editor?",
                    )
                {
                    return;
                }
                set_text(self.body, "");
                self.thread_id.clear();
                self.draft_version = None;
                Some(rpc("sms", "resolveConversation", json!({"address":input})))
            }
            (9, "Search messages") => Some(rpc(
                "sms",
                "searchMessages",
                json!({"query":get_text(self.search),"limit":40}),
            )),
            (9, "Send SMS") => {
                let body = get_text(self.body);
                if self.sms_pending {
                    self.set_status("Wait for the current SMS submission");
                    return;
                }
                if input.trim().is_empty() || body.trim().is_empty() {
                    self.set_status("Enter a recipient and a message");
                    return;
                }
                if self.draft_version.is_none() {
                    self.set_status(
                        "Open or create a conversation and load its shared draft first",
                    );
                    return;
                }
                if text(&self.conversation, "address") != input {
                    self.set_status("Open the selected recipient before sending");
                    return;
                }
                if self.pending >= 8 || self.engine.is_none() {
                    self.set_status("Wait for the current operations to finish");
                    return;
                }
                self.sms_pending = true;
                let mut data = json!({"address":input,"body":body});
                if let Some(v) = self.draft_version {
                    data["draftVersion"] = json!(v);
                }
                Some(json!({"method":"sms","data":data}))
            }
            (9, "Mark read") | (9, "Archive") => {
                let id = if self.thread_id.is_empty() {
                    text(&d, "id")
                } else {
                    self.thread_id.clone()
                };
                if id.is_empty() {
                    self.set_status("Select a conversation first");
                    return;
                }
                Some(rpc(
                    "sms",
                    if *label == "Mark read" {
                        "markRead"
                    } else {
                        "setConversation"
                    },
                    json!({"threadId":id,"archived":true}),
                ))
            }
            (9, "Load more") => Some(rpc(
                "sms",
                if self.thread_id.is_empty() {
                    "listConversations"
                } else {
                    "listMessages"
                },
                json!({"threadId":self.thread_id,"limit":60,"cursor":self.cursor}),
            )),
            (9, "Save draft") => {
                if text(&self.conversation, "address") != input {
                    self.set_status("Open the selected recipient before saving a draft");
                    return;
                }
                if let Some(version) = self.draft_version {
                    Some(rpc(
                        "sms",
                        "setDraft",
                        json!({"address":input,"body":get_text(self.body),"expectedVersion":version}),
                    ))
                } else {
                    self.set_status("Open a conversation and load its shared draft first");
                    None
                }
            }
            (9, "Pin / unpin") | (9, "Mute / unmute") => {
                let c = if self.conversation.is_null() {
                    &d
                } else {
                    &self.conversation
                };
                let id = text(c, "id");
                if id.is_empty() {
                    self.set_status("Select a conversation first");
                    return;
                }
                let key = if *label == "Pin / unpin" {
                    "pinned"
                } else {
                    "muted"
                };
                let mut data = json!({"threadId":id});
                data[key] = json!(c[key] != true);
                Some(rpc("sms", "setConversation", data))
            }
            (9, "Delete thread") => {
                let c = if self.conversation.is_null() {
                    &d
                } else {
                    &self.conversation
                };
                let id = text(c, "id");
                if id.is_empty() {
                    self.set_status("Select a conversation first");
                    return;
                }
                if self.confirm(
                    "Delete conversation?",
                    "Delete this SMS conversation from your phone?",
                ) {
                    Some(rpc("sms", "deleteConversation", json!({"threadId":id})))
                } else {
                    None
                }
            }
            (10, "Pair a device") => Some(json!({"method":"pair"})),
            (10, "Approve") | (10, "Decline") => {
                let pending = &d["pending"];
                if pending.is_null() {
                    self.set_status("Select a pending pairing request");
                    return;
                }
                if *label=="Approve" && !self.confirm("Approve this phone?",&format!("Give {} access to this computer?\n\nDevice identity: {}\n\nCompare this computer's full fingerprint on the phone first.",text(pending,"name"),text(pending,"id"))){return;}
                Some(
                    json!({"method":"approve","device":pending["id"],"data":{"approved":*label=="Approve"}}),
                )
            }
            (10, "Disconnect") => Some(json!({"method":"disconnect"})),
            (10, "Unpair") => {
                if self.confirm(
                    "Remove this phone?",
                    "Revoke this phone's access? You will need to pair it again.",
                ) {
                    Some(json!({"method":"unpair"}))
                } else {
                    None
                }
            }
            (10, "Toggle selected") => {
                self.toggle_setting();
                None
            }
            _ => None,
        };
        if let Some(req) = command {
            self.send(req);
        }
        self.layout();
    }
    unsafe fn toggle_setting(&mut self) {
        let d = self.selected_data.clone();
        let key = text(&d, "setting");
        let enabled = d["enabled"] != true;
        if key == "appearance" {
            self.toggle_theme();
            return;
        }
        if key == "startup" {
            self.toggle_startup();
            return;
        }
        if !d["policy"].is_null() {
            self.send(json!({"method":"policy","feature":d["policy"],"data":{"enabled":enabled}}));
            return;
        }
        if matches!(key.as_str(), "fingerprint" | "address" | "") {
            self.set_status("Select a switchable setting or feature");
            return;
        }
        if enabled
            && matches!(
                key.as_str(),
                "unattended" | "automation" | "automation_control" | "collection"
            )
        {
            let message=match key.as_str(){"unattended"=>"Allow this phone to start viewing and controlling Windows without a new confirmation?","automation"=>"Allow programs running as your Windows user to read paired device state?","automation_control"=>"Allow programs running as your Windows user to send phone commands and files?",_=>"Collect Windows battery, network, media, hardware, and active-app usage into a local CSV? It keeps the last 30 minutes and is deleted when collection is disabled. There is no upload."};
            if !self.confirm("Enable this preference?", message) {
                return;
            }
        }
        let (feature, data) = if key == "automation_control" {
            ("automation", json!({"enabled":true,"control":enabled}))
        } else if key == "automation" {
            (
                "automation",
                json!({"enabled":enabled,"control":enabled && self.snapshot["automation_control"]==true}),
            )
        } else {
            (key.as_str(), json!({"enabled":enabled}))
        };
        self.send(json!({"method":"setting","feature":feature,"data":data}));
    }
    unsafe fn toggle_theme(&mut self) {
        self.dark = !self.dark;
        self.apply_theme();
        if !self.demo {
            let _ = std::fs::create_dir_all(&self.state_dir);
            let _ = std::fs::write(
                self.state_dir.join("native-appearance.txt"),
                if self.dark { "dark" } else { "light" },
            );
        }
    }
    unsafe fn choose_files(&mut self) {
        let mut buffer = vec![0u16; 32768];
        let filter = wide("All files\0*.*\0");
        let mut dialog = OPENFILENAMEW {
            lStructSize: size_of::<OPENFILENAMEW>() as u32,
            hwndOwner: self.hwnd,
            lpstrFilter: filter.as_ptr(),
            lpstrFile: buffer.as_mut_ptr(),
            nMaxFile: buffer.len() as u32,
            Flags: OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_ALLOWMULTISELECT | OFN_NOCHANGEDIR,
            ..zeroed()
        };
        if GetOpenFileNameW(&mut dialog) == 0 {
            return;
        }
        let parts: Vec<String> = buffer
            .split(|c| *c == 0)
            .take_while(|s| !s.is_empty())
            .map(String::from_utf16_lossy)
            .collect();
        let paths = if parts.len() == 1 {
            vec![PathBuf::from(&parts[0])]
        } else {
            parts[1..]
                .iter()
                .map(|p| PathBuf::from(&parts[0]).join(p))
                .collect()
        };
        self.add_files(paths);
    }
    unsafe fn add_files(&mut self, paths: Vec<PathBuf>) {
        for path in paths {
            if self.files.len() >= 64 {
                self.set_status("Send the current selection before adding more files");
                break;
            }
            match std::fs::metadata(&path) {
                Ok(m) if m.is_file() && m.len() <= 64 * 1024 * 1024 => {
                    let p = path.to_string_lossy().to_string();
                    if !self.files.contains(&p) {
                        self.files.push(p);
                    }
                }
                _ => self.set_status("Choose regular files no larger than 64 MB"),
            }
        }
        self.navigate(2);
    }
    unsafe fn open_path(&self, path: &str) {
        if !path.is_empty() {
            ShellExecuteW(
                self.hwnd,
                wide("open").as_ptr(),
                wide(path).as_ptr(),
                null(),
                null(),
                SW_SHOWNORMAL,
            );
        }
    }
    unsafe fn open_selected(&mut self) {
        match self.page {
            0 => {
                let url = text(&self.selected_data, "value");
                if url.starts_with("https://") || url.starts_with("http://") {
                    self.open_path(&url);
                }
            }
            2 => self.action(3),
            3 => self.action(1),
            9 => self.action(1),
            _ => self.select_row(),
        }
    }
    unsafe fn copy(&self, value: &str) -> bool {
        if OpenClipboard(self.hwnd) == 0 {
            return false;
        }
        let s = wide(value);
        let memory = GlobalAlloc(GMEM_MOVEABLE, s.len() * 2);
        let mut success = false;
        if !memory.is_null() {
            let p = GlobalLock(memory);
            if !p.is_null() {
                std::ptr::copy_nonoverlapping(s.as_ptr() as *const u8, p as *mut u8, s.len() * 2);
                GlobalUnlock(memory);
                EmptyClipboard();
                if SetClipboardData(13, memory).is_null() {
                    GlobalFree(memory);
                } else {
                    success = true;
                }
            } else {
                GlobalFree(memory);
            }
        }
        CloseClipboard();
        if success {
            self.set_status("Copied to clipboard");
        }
        success
    }
    unsafe fn read_clipboard(&self) -> Option<String> {
        if OpenClipboard(self.hwnd) == 0 {
            return None;
        }
        let handle = GetClipboardData(13);
        let mut result = None;
        if !handle.is_null() {
            let p = GlobalLock(handle) as *const u16;
            if !p.is_null() {
                let cap = (GlobalSize(handle) / 2).min(65536);
                let slice = std::slice::from_raw_parts(p, cap);
                let len = slice.iter().position(|c| *c == 0).unwrap_or(cap);
                let value = String::from_utf16_lossy(&slice[..len]);
                if value.len() <= 65280 {
                    result = Some(value);
                }
                GlobalUnlock(handle);
            }
        }
        CloseClipboard();
        result
    }
    unsafe fn sync_incoming_clipboard(&mut self) {
        let d = self.selected_device();
        if !self.connected() || items(&d["disabled"]).contains(&json!("clipboard")) {
            self.last_incoming_clipboard = None;
            return;
        }
        let incoming = text(&d["state"]["clipboard"], "text");
        if d["state"]["clipboard"]["text"].is_string()
            && Some(&incoming) != self.last_incoming_clipboard.as_ref()
        {
            let Some(current) = self.read_clipboard() else {
                return;
            };
            if incoming != current {
                if self.copy(&incoming) {
                    self.last_incoming_clipboard = Some(incoming);
                }
            } else {
                self.last_incoming_clipboard = Some(incoming);
            }
        }
    }
    unsafe fn send_clipboard(&mut self) {
        let Some(content) = self.read_clipboard() else {
            return;
        };
        self.send(request("clipboard", "set", json!({"text":content})));
    }
    unsafe fn add_tray(&mut self) {
        self.tray = zeroed();
        self.tray.cbSize = size_of::<NOTIFYICONDATAW>() as u32;
        self.tray.hWnd = self.hwnd;
        self.tray.uID = 1;
        self.tray.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        self.tray.uCallbackMessage = WM_TRAY;
        self.tray.hIcon = LoadIconW(GetModuleHandleW(null()), make_int_resource(1));
        let tip = wide("Unity · local phone companion");
        self.tray.szTip[..tip.len()].copy_from_slice(&tip);
        Shell_NotifyIconW(NIM_ADD, &self.tray);
    }
    unsafe fn notify(&mut self, title: &str, body: &str) {
        fn write_fixed(target: &mut [u16], value: &str) {
            target.fill(0);
            let limit = target.len().saturating_sub(1);
            for (slot, ch) in target.iter_mut().take(limit).zip(value.encode_utf16()) {
                *slot = ch;
            }
        }
        write_fixed(&mut self.tray.szInfoTitle, title);
        write_fixed(&mut self.tray.szInfo, body);
        self.tray.dwInfoFlags = NIIF_INFO;
        self.tray.uFlags = NIF_INFO;
        Shell_NotifyIconW(NIM_MODIFY, &self.tray);
        self.tray.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    }
    unsafe fn open_companion(&mut self, kind: companion::Kind, hidden: bool) -> HWND {
        let current = if kind == companion::Kind::Phone {
            self.phone_window
        } else {
            self.messages_window
        };
        if !current.is_null() && IsWindow(current) != 0 {
            if !hidden {
                ShowWindow(current, SW_SHOW);
                SetForegroundWindow(current);
            }
            return current;
        }
        let tx = self.engine.as_ref().map(|e| e.tx.clone());
        let hwnd = companion::open(
            self.hwnd,
            kind,
            tx,
            &self.snapshot,
            self.demo,
            self.dark,
            hidden,
        );
        if kind == companion::Kind::Phone {
            self.phone_window = hwnd;
        } else {
            self.messages_window = hwnd;
        }
        hwnd
    }
    unsafe fn tray_menu(&self) {
        let menu = CreatePopupMenu();
        for (id, title) in [
            (ID_PAGE, "Open Unity"),
            (ID_PAGE + 8, "Unity Phone"),
            (ID_PAGE + 9, "Unity Messages"),
            (ID_PAIR, "Pair a device"),
            (ID_QUIT, "Quit Unity"),
        ] {
            AppendMenuW(menu, MF_STRING, id, wide(title).as_ptr());
        }
        let mut p: POINT = zeroed();
        GetCursorPos(&mut p);
        SetForegroundWindow(self.hwnd);
        TrackPopupMenu(menu, TPM_RIGHTBUTTON, p.x, p.y, 0, self.hwnd, null());
        DestroyMenu(menu);
    }
    unsafe fn toggle_startup(&mut self) {
        // Use a fixed registry operation through the OS API, not a shell command.
        let exe = std::env::current_exe().unwrap_or_default();
        let value = format!("\"{}\" --background", exe.display());
        if set_startup(if self.startup { None } else { Some(&value) }).is_ok() {
            self.startup = !self.startup;
            self.set_status(if self.startup {
                "Start at sign-in enabled"
            } else {
                "Start at sign-in disabled"
            });
        } else {
            self.set_status("Could not update the Windows sign-in preference");
        }
    }
    unsafe fn advanced(&mut self) {
        if !self.advanced.is_null() {
            ShowWindow(self.advanced, SW_SHOW);
            SetForegroundWindow(self.advanced);
            return;
        }
        let h = CreateWindowExW(
            WS_EX_DLGMODALFRAME,
            wide("Unity.Rust.Command").as_ptr(),
            wide("Unity — Command inspector").as_ptr(),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_VISIBLE,
            100,
            100,
            self.scale(650),
            self.scale(510),
            self.hwnd,
            null_mut(),
            GetModuleHandleW(null()),
            self as *mut _ as *const _,
        );
        self.advanced = h;
    }
    unsafe fn draw_control(&self, item: &DRAWITEMSTRUCT) {
        let nav = item.CtlType == ODT_LISTBOX;
        if nav && item.itemID == u32::MAX {
            return;
        }
        let selected = nav && item.itemID as usize == self.page
            || !nav
                && (ID_SETTINGS_SECTION..ID_SETTINGS_SECTION + 3).contains(&(item.CtlID as usize))
                && item.CtlID as usize - ID_SETTINGS_SECTION == self.settings_section;
        let disabled = item.itemState & ODS_DISABLED != 0;
        let pressed = item.itemState & ODS_SELECTED != 0;
        let primary = !nav && item.CtlID as usize == ID_PAIR;
        let p = self.palette();
        fill(
            item.hDC,
            item.rcItem,
            if nav || (primary && client_width(self.hwnd, self.dpi) >= ui::SHELL_BREAKPOINT) {
                p.sidebar
            } else {
                p.background
            },
        );
        let mut r = item.rcItem;
        InflateRect(&mut r, -self.scale(3), -self.scale(3));
        let bg = if selected {
            p.selection
        } else if primary && !disabled {
            if self.dark {
                rgb(42, 99, 185)
            } else {
                p.accent
            }
        } else if pressed {
            p.border
        } else if nav {
            p.sidebar
        } else {
            p.surface
        };
        fill(item.hDC, r, bg);
        SelectObject(item.hDC, self.font);
        SetBkMode(item.hDC, TRANSPARENT as i32);
        SetTextColor(
            item.hDC,
            if disabled {
                p.secondary
            } else if primary {
                rgb(255, 255, 255)
            } else if selected {
                p.selected_text
            } else {
                p.text
            },
        );
        let label = if nav {
            PAGES
                .get(item.itemID as usize)
                .copied()
                .unwrap_or("")
                .to_owned()
        } else {
            get_text(item.hwndItem)
        };
        if nav {
            r.left += self.scale(16);
        }
        DrawTextW(
            item.hDC,
            wide(&label).as_ptr(),
            -1,
            &mut r,
            (if nav { DT_LEFT } else { DT_CENTER })
                | DT_VCENTER
                | DT_SINGLELINE
                | DT_NOPREFIX
                | DT_END_ELLIPSIS,
        );
        if item.itemState & ODS_FOCUS != 0 {
            InflateRect(&mut r, -3, -3);
            DrawFocusRect(item.hDC, &r);
        }
    }

    unsafe fn paint(&self) {
        let mut ps: PAINTSTRUCT = zeroed();
        let dc = BeginPaint(self.hwnd, &mut ps);
        let mut r: RECT = zeroed();
        GetClientRect(self.hwnd, &mut r);
        let memory = CreateCompatibleDC(dc);
        let bitmap = CreateCompatibleBitmap(dc, r.right.max(1), r.bottom.max(1));
        let old = SelectObject(memory, bitmap);
        let p = self.palette();
        fill(memory, r, p.background);
        let w = r.right * 96 / self.dpi as i32;
        let h = r.bottom * 96 / self.dpi as i32;
        let compact = w < ui::SHELL_BREAKPOINT;
        let rect = |x, y, w, h| RECT {
            left: self.scale(x),
            top: self.scale(y),
            right: self.scale(x + w),
            bottom: self.scale(y + h),
        };
        let draw = |value: &str, x, y, w, h, font, color| {
            SelectObject(memory, font);
            SetBkMode(memory, TRANSPARENT as i32);
            SetTextColor(memory, color);
            let mut r = rect(x, y, w, h);
            DrawTextW(
                memory,
                wide(value).as_ptr(),
                -1,
                &mut r,
                DT_LEFT | DT_END_ELLIPSIS | DT_NOPREFIX | DT_SINGLELINE | DT_VCENTER,
            );
        };
        if !compact {
            fill(memory, rect(0, 0, ui::SIDEBAR, h), p.sidebar);
            draw("Unity", 24, 16, 192, 30, self.heading_font, p.text);
            draw(
                if self.demo {
                    "Preview · sample data"
                } else {
                    "Local. Private. Connected."
                },
                20,
                h - 47,
                200,
                18,
                self.small_font,
                p.secondary,
            );
        }
        if self.page == 0 && (!self.overview_details || h >= 580) {
            let left = if compact { 16 } else { ui::SIDEBAR + 28 };
            let width = w - left - if compact { 16 } else { 28 };
            let header = if compact { 66 } else { 24 };
            let y = header + if self.overview_details { 92 } else { 58 };
            let gap = 12;
            let count = if self.overview_details { 3 } else { 2 };
            let cw = (width - gap * (count - 1)) / count;
            let d = self.selected_device();
            let battery = d["state"]["battery"]["level"]
                .as_u64()
                .map(|v| format!("{v}%"))
                .unwrap_or("—".into());
            let network = text(&d["state"]["network"], "kind");
            let metrics = [
                (
                    "Connection",
                    if self.connected() {
                        "Connected".into()
                    } else {
                        "Offline".into()
                    },
                    "Wi-Fi / Bluetooth",
                ),
                (
                    "Battery",
                    battery,
                    if d["state"]["battery"]["charging"] == true {
                        "Charging"
                    } else {
                        "Phone battery"
                    },
                ),
                (
                    "Network",
                    if network.is_empty() {
                        "—".into()
                    } else {
                        network
                    },
                    "Phone network",
                ),
            ];
            for (i, (label, value, hint)) in metrics.iter().take(count as usize).enumerate() {
                let x = left + i as i32 * (cw + gap);
                fill(memory, rect(x, y, cw, 98), p.border);
                fill(memory, rect(x + 1, y + 1, cw - 2, 96), p.surface);
                draw(
                    label,
                    x + 16,
                    y + 10,
                    cw - 32,
                    20,
                    self.small_font,
                    p.secondary,
                );
                draw(
                    value,
                    x + 16,
                    y + 35,
                    cw - 32,
                    28,
                    self.heading_font,
                    p.text,
                );
                draw(
                    hint,
                    x + 16,
                    y + 69,
                    cw - 32,
                    18,
                    self.small_font,
                    p.secondary,
                );
            }
        }
        for field in [self.search, self.input, self.body] {
            if GetWindowLongPtrW(field, GWL_STYLE) as u32 & WS_VISIBLE == 0 {
                continue;
            }
            let mut bounds: RECT = zeroed();
            GetWindowRect(field, &mut bounds);
            let mut tl = POINT {
                x: bounds.left,
                y: bounds.top,
            };
            let mut br = POINT {
                x: bounds.right,
                y: bounds.bottom,
            };
            ScreenToClient(self.hwnd, &mut tl);
            ScreenToClient(self.hwnd, &mut br);
            let mut frame = RECT {
                left: tl.x - self.scale(11),
                top: tl.y - self.scale(5),
                right: br.x + self.scale(11),
                bottom: br.y + self.scale(5),
            };
            fill(
                memory,
                frame,
                if GetFocus() == field {
                    p.accent
                } else {
                    p.border
                },
            );
            InflateRect(&mut frame, -1, -1);
            fill(memory, frame, p.surface);
        }
        BitBlt(dc, 0, 0, r.right, r.bottom, memory, 0, 0, SRCCOPY);
        SelectObject(memory, old);
        DeleteObject(bitmap);
        DeleteDC(memory);
        EndPaint(self.hwnd, &ps);
    }

    unsafe fn smoke_test(&mut self, path: &PathBuf) {
        let companion_checks = companion::smoke(self.hwnd);
        for (kind, name) in [
            (companion::Kind::Phone, "phone"),
            (companion::Kind::Messages, "messages"),
        ] {
            let hwnd = self.open_companion(kind, true);
            crate::capture::save(hwnd, &path.with_file_name(format!("{name}-companion.bmp")));
        }
        let mut checks = vec![];
        for (page, _) in PAGES.iter().enumerate() {
            self.navigate(page);
            if matches!(page, 3 | 8 | 9) {
                capture::save(self.hwnd, &path.with_file_name(format!("page-{page}.bmp")));
            }
            checks.push(json!({"page":PAGES[page],"columns":SendMessageW(self.table,LVM_GETHEADER,0,0)!=0,"actions":self.actions.len(),"rows":self.visible.len()}));
        }
        self.navigate(0);
        let quiet_overview = GetWindowLongPtrW(self.table, GWL_STYLE) as u32 & WS_VISIBLE == 0
            && GetWindowLongPtrW(self.search, GWL_STYLE) as u32 & WS_VISIBLE == 0;
        self.overview_details = true;
        self.layout();
        let details_available = GetWindowLongPtrW(self.table, GWL_STYLE) as u32 & WS_VISIBLE != 0;
        self.overview_details = false;
        self.layout();
        let mut settings_seen = std::collections::HashSet::new();
        let setting_count = pages::model(
            10,
            &self.snapshot,
            &self.selected_device(),
            &self.cache[10],
            &self.files,
        )
        .rows
        .len();
        for section in 0..3 {
            self.settings_section = section;
            self.navigate(10);
            for row in &self.rows {
                settings_seen.insert(row.data.to_string());
            }
            if section == 0 {
                capture::save(self.hwnd, &path.with_file_name("settings-general.bmp"));
            }
        }
        let settings_preserved = settings_seen.len() == setting_count;
        self.settings_section = 0;
        self.navigate(0);
        set_text(self.search, "battery");
        self.rebuild_table(false);
        let filtered = self.visible.len() == 1;
        set_text(self.search, "");
        self.rebuild_table(false);
        let mut resize_checks = vec![];
        let mut original: RECT = zeroed();
        GetWindowRect(self.hwnd, &mut original);
        for (width, height) in [(500, 560), (700, 650), (1000, 800)] {
            SetWindowPos(
                self.hwnd,
                null_mut(),
                -16000,
                -16000,
                self.scale(width),
                self.scale(height),
                SWP_NOZORDER | SWP_NOACTIVATE,
            );
            for page in 0..PAGES.len() {
                self.navigate(page);
                let fits = [
                    self.tabs,
                    self.search,
                    self.table,
                    self.heading,
                    self.subtitle,
                    self.input,
                    self.body,
                    self.details,
                    self.input_label,
                    self.body_label,
                ]
                .into_iter()
                .chain(self.toolbar.iter().copied())
                .chain(self.actions.iter().copied())
                .all(|h| ui::control_fits(self.hwnd, h, false))
                    && ui::control_fits(self.hwnd, self.device, true);
                resize_checks
                    .push(json!({"page":PAGES[page],"width":width,"height":height,"fits":fits}));
            }
            if width == 500 {
                self.navigate(0);
                capture::save(self.hwnd, &path.with_file_name("unity-compact.bmp"));
            }
        }
        SetWindowPos(
            self.hwnd,
            null_mut(),
            original.left,
            original.top,
            original.right - original.left,
            original.bottom - original.top,
            SWP_NOZORDER | SWP_NOACTIVATE,
        );
        self.navigate(0);
        let responsive = resize_checks.iter().all(|c| c["fits"] == true);
        for hwnd in [self.phone_window, self.messages_window] {
            companion::compact_previews(hwnd, path.parent().unwrap());
        }
        self.dark = true;
        self.apply_theme();
        for (hwnd, name) in [
            (self.phone_window, "phone"),
            (self.messages_window, "messages"),
        ] {
            capture::save(
                hwnd,
                &path.with_file_name(format!("{name}-companion-dark.bmp")),
            );
        }
        capture::save(self.hwnd, &path.with_file_name("dark.bmp"));
        self.dark = false;
        self.apply_theme();
        self.layout();
        let result = json!({"ok":companion_checks["ok"]==true&&filtered&&responsive&&quiet_overview&&details_available&&settings_preserved&&checks.iter().all(|c|c["columns"]==true&&c["actions"].as_u64().unwrap_or(0)>0),"companions":companion_checks,"filter":filtered,"pages":checks,"quiet_overview":quiet_overview,"details_available":details_available,"settings_preserved":settings_preserved,"responsive":responsive,"resize_checks":resize_checks,"dpi":self.dpi,"backend_started":self.engine.is_some(),"native_controls":true});
        let _ = std::fs::write(path, serde_json::to_string_pretty(&result).unwrap());
        capture::save(self.hwnd, &path.with_extension("bmp"));
        self.exiting = true;
        DestroyWindow(self.hwnd);
    }
}
unsafe fn client_width(hwnd: HWND, dpi: u32) -> i32 {
    let mut r: RECT = zeroed();
    GetClientRect(hwnd, &mut r);
    r.right * 96 / dpi as i32
}
unsafe fn fill(dc: HDC, r: RECT, color: u32) {
    let brush = CreateSolidBrush(color);
    FillRect(dc, &r, brush);
    DeleteObject(brush);
}
// A minimal registry binding keeps the Rust executable independent of a shell.
#[link(name = "advapi32")]
extern "system" {
    fn RegCreateKeyExW(
        key: isize,
        sub: *const u16,
        res: u32,
        class: *const u16,
        options: u32,
        access: u32,
        security: *const std::ffi::c_void,
        result: *mut isize,
        disposition: *mut u32,
    ) -> i32;
    fn RegSetValueExW(
        key: isize,
        name: *const u16,
        res: u32,
        kind: u32,
        data: *const u8,
        len: u32,
    ) -> i32;
    fn RegDeleteValueW(key: isize, name: *const u16) -> i32;
    fn RegCloseKey(key: isize) -> i32;
}
unsafe fn set_startup(value: Option<&str>) -> Result<(), ()> {
    let mut key = 0isize;
    let status = RegCreateKeyExW(
        0x80000001u32 as i32 as isize,
        wide("Software\\Microsoft\\Windows\\CurrentVersion\\Run").as_ptr(),
        0,
        null(),
        0,
        0x0002,
        null(),
        &mut key,
        null_mut(),
    );
    if status != 0 {
        return Err(());
    }
    let name = wide("UnityWindows");
    let result = if let Some(v) = value {
        let data = wide(v);
        RegSetValueExW(
            key,
            name.as_ptr(),
            0,
            1,
            data.as_ptr() as *const _,
            (data.len() * 2) as u32,
        )
    } else {
        RegDeleteValueW(key, name.as_ptr())
    };
    RegCloseKey(key);
    if result == 0 || result == 2 {
        Ok(())
    } else {
        Err(())
    }
}

unsafe extern "system" fn procedure(hwnd: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    if message == WM_NCCREATE {
        let cs = &*(l as *const CREATESTRUCTW);
        let app = cs.lpCreateParams as *mut App;
        (*app).hwnd = hwnd;
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, app as isize);
    }
    let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut App;
    if ptr.is_null() {
        return DefWindowProcW(hwnd, message, w, l);
    }
    let app = &mut *ptr;
    match message {
        WM_CREATE => {
            app.create();
            0
        }
        WM_SIZE => {
            app.layout();
            0
        }
        WM_PAINT => {
            app.paint();
            0
        }
        WM_MEASUREITEM => {
            (*(l as *mut MEASUREITEMSTRUCT)).itemHeight = app.scale(42) as u32;
            1
        }
        WM_SETTINGCHANGE | WM_THEMECHANGED => {
            app.apply_theme();
            0
        }
        WM_DRAWITEM => {
            app.draw_control(&*(l as *const DRAWITEMSTRUCT));
            1
        }
        WM_ERASEBKGND => 1,
        WM_GETMINMAXINFO => {
            let info = &mut *(l as *mut MINMAXINFO);
            info.ptMinTrackSize = POINT {
                x: app.scale(500),
                y: app.scale(560),
            };
            0
        }
        WM_DPICHANGED => {
            app.dpi = (w & 0xffff) as u32;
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
            app.make_fonts();
            app.set_row_spacing();
            SendMessageW(app.tabs, LB_SETITEMHEIGHT, 0, app.scale(42) as isize);
            for h in [
                app.device,
                app.search,
                app.tabs,
                app.table,
                app.subtitle,
                app.input,
                app.body,
                app.details,
                app.status,
                app.input_label,
                app.body_label,
            ]
            .into_iter()
            .chain(app.toolbar.clone())
            .chain(app.actions.clone())
            {
                SendMessageW(h, WM_SETFONT, app.font as usize, 1);
            }
            SendMessageW(app.heading, WM_SETFONT, app.heading_font as usize, 1);
            app.rebuild_table(true);
            app.layout();
            0
        }
        WM_TIMER => {
            if let Some(path) = app.smoke.take() {
                app.smoke_test(&path);
            } else {
                app.poll();
            }
            0
        }
        WM_COMMAND => {
            let id = w & 0xffff;
            let code = (w >> 16) & 0xffff;
            if matches!(id, ID_SEARCH | ID_INPUT | ID_BODY)
                && matches!(code,x if x==EN_SETFOCUS as usize || x==EN_KILLFOCUS as usize)
            {
                InvalidateRect(hwnd, null(), 0);
            }
            if id == ID_TABS && code == LBN_SELCHANGE as usize {
                let page = SendMessageW(app.tabs, LB_GETCURSEL, 0, 0) as usize;
                PostMessageW(hwnd, WM_ACTION, ID_PAGE + page, 0);
                return 0;
            }
            if id == ID_DEVICE && code == CBN_SELCHANGE as usize && !app.rebuilding {
                let i = SendMessageW(app.device, CB_GETCURSEL, 0, 0) as usize;
                if let Some(d) = items(&app.snapshot["devices"]).get(i) {
                    if app.page==9 && (app.sms_pending || (!get_text(app.body).is_empty() && !app.confirm("Change phone?","The text in the editor has not been saved automatically. Change phones and discard it?"))) {
                        app.rebuilding=true;
                        let previous=items(&app.snapshot["devices"]).iter().position(|v|text(v,"id")==app.device_id).unwrap_or(0);
                        SendMessageW(app.device,CB_SETCURSEL,previous,0);app.rebuilding=false;
                        if app.sms_pending {app.set_status("Wait for the current SMS submission to finish");}
                        return 0;
                    }
                    app.device_id = text(d, "id");
                    app.send_target = None;
                    app.last_incoming_clipboard = None;
                    app.cache = vec![Value::Null; PAGES.len()];
                    app.battery.clear();
                    app.thread_id.clear();
                    app.conversation = Value::Null;
                    app.draft_version = None;
                    app.navigate(app.page);
                }
                return 0;
            }
            if id == ID_SEARCH && code == EN_CHANGE as usize && !app.rebuilding {
                app.rebuild_table(false);
                return 0;
            }
            if code == 0 || code == 1 {
                PostMessageW(hwnd, WM_ACTION, id, 0);
            }
            0
        }
        WM_ACTION => {
            let id = w;
            if (ID_ACTION..ID_ACTION + 20).contains(&id) {
                app.action(id - ID_ACTION);
            } else if (ID_PAGE..ID_PAGE + PAGES.len()).contains(&id) {
                if id == ID_PAGE + 8 || id == ID_PAGE + 9 {
                    app.open_companion(
                        if id == ID_PAGE + 8 {
                            companion::Kind::Phone
                        } else {
                            companion::Kind::Messages
                        },
                        false,
                    );
                    SendMessageW(app.tabs, LB_SETCURSEL, app.page, 0);
                    return 0;
                }
                ShowWindow(hwnd, SW_SHOW);
                SetForegroundWindow(hwnd);
                app.navigate(id - ID_PAGE);
            } else {
                match id {
                    ID_NAV => {
                        let menu = CreatePopupMenu();
                        for (i, title) in PAGES.iter().enumerate() {
                            AppendMenuW(menu, MF_STRING, ID_PAGE + i, wide(title).as_ptr());
                        }
                        let mut r: RECT = zeroed();
                        GetWindowRect(app.toolbar[2], &mut r);
                        TrackPopupMenu(menu, TPM_LEFTALIGN, r.left, r.bottom, 0, hwnd, null());
                        DestroyMenu(menu);
                    }
                    ID_MORE_ACTIONS => {
                        let menu = CreatePopupMenu();
                        if app.page == 0 {
                            AppendMenuW(
                                menu,
                                MF_STRING,
                                ID_DETAILS_VIEW,
                                wide(if app.overview_details {
                                    "Hide device details"
                                } else {
                                    "Device details"
                                })
                                .as_ptr(),
                            );
                        }
                        for (i, button) in app.actions.iter().enumerate() {
                            if GetWindowLongPtrW(*button, GWL_STYLE) as u32 & WS_VISIBLE == 0 {
                                AppendMenuW(
                                    menu,
                                    MF_STRING
                                        | if IsWindowEnabled(*button) == 0 {
                                            MF_GRAYED
                                        } else {
                                            0
                                        },
                                    ID_ACTION + i,
                                    wide(&get_text(*button)).as_ptr(),
                                );
                            }
                        }
                        let mut r: RECT = zeroed();
                        GetWindowRect(app.toolbar[3], &mut r);
                        TrackPopupMenu(menu, TPM_RIGHTALIGN, r.right, r.bottom, 0, hwnd, null());
                        DestroyMenu(menu);
                    }
                    ID_DETAILS_VIEW => {
                        app.overview_details = !app.overview_details;
                        app.layout();
                    }
                    id if (ID_SETTINGS_SECTION..ID_SETTINGS_SECTION + 3).contains(&id) => {
                        app.settings_section = id - ID_SETTINGS_SECTION;
                        app.selected_data = Value::Null;
                        app.signature.clear();
                        app.rebuild_table(false);
                        app.layout();
                        InvalidateRect(app.hwnd, null(), 0);
                    }
                    ID_REFRESH => app.refresh(),
                    600 => {
                        if app.page == 0 {
                            app.overview_details = true;
                            app.layout();
                        }
                        SetFocus(app.search);
                    }
                    ID_PAIR => {
                        app.settings_section = 2;
                        app.navigate(10);
                        app.send(json!({"method":"pair"}));
                    }
                    ID_QUIT => {
                        if !companion::can_quit(app.phone_window)
                            || !companion::can_quit(app.messages_window)
                        {
                            return 0;
                        }
                        if app.sms_pending {
                            app.set_status("Wait for the current SMS submission to finish");
                            return 0;
                        }
                        if app.page==9 && !get_text(app.body).is_empty() && !app.confirm("Quit Unity?","The text in the editor has not been saved automatically. Quit and discard it?"){return 0;}
                        app.exiting = true;
                        DestroyWindow(hwnd);
                    }
                    ID_THEME => app.toggle_theme(),
                    ID_HIDE => {
                        ShowWindow(hwnd, SW_HIDE);
                    }
                    ID_OPEN => app.open_selected(),
                    ID_COPY => {
                        app.copy(&get_text(app.details));
                    }
                    ID_CLIPBOARD => app.send_clipboard(),
                    ID_ADVANCED => app.advanced(),
                    ID_ABOUT => {
                        MessageBoxW(hwnd,wide("Unity 1.4 · Native desktop\n\nRust + Win32 common controls\nDesign references: Notepad++ and Windows 10 Task Manager\n\nThis migration uses the existing .NET transport and Windows services in a private headless process.\nWindows 10 build 19041 or later.").as_ptr(),wide("About Unity").as_ptr(),MB_OK|MB_ICONINFORMATION);
                    }
                    _ => {}
                }
            }
            0
        }
        companion::OPEN_MESSAGES => {
            let request = (*(l as *const Value)).clone();
            let window = app.open_companion(companion::Kind::Messages, false);
            companion::compose(window, &request);
            0
        }
        WM_NOTIFY => {
            let hdr = &*(l as *const NMHDR);
            if hdr.hwndFrom == app.tabs && hdr.code == TCN_SELCHANGE {
                let page = SendMessageW(app.tabs, LB_GETCURSEL, 0, 0) as usize;
                PostMessageW(hwnd, WM_ACTION, ID_PAGE + page, 0);
            }
            if hdr.hwndFrom == app.table {
                if hdr.code == LVN_ITEMCHANGED && !app.rebuilding {
                    app.select_row();
                }
                if hdr.code == NM_DBLCLK {
                    PostMessageW(hwnd, WM_ACTION, ID_OPEN, 0);
                }
                if hdr.code == LVN_GETEMPTYMARKUP {
                    let markup = &mut *(l as *mut NMLVEMPTYMARKUP);
                    markup.dwFlags = EMF_CENTERED;
                    let s = wide(if app.demo {
                        "No sample items in this view"
                    } else if app.connected() {
                        "No items to display. Use Refresh to load phone data."
                    } else {
                        "Connect your phone to see this view. Pair a device in Settings."
                    });
                    let n = s.len().min(markup.szMarkup.len());
                    markup.szMarkup[..n].copy_from_slice(&s[..n]);
                    return 1;
                }
                if hdr.code == LVN_COLUMNCLICK {
                    let info = &*(l as *const NMLISTVIEW);
                    let col = info.iSubItem as usize;
                    app.sort_descending = app.sort_column == Some(col) && !app.sort_descending;
                    app.sort_column = Some(col);
                    app.rebuild_table(false);
                }
            }
            0
        }
        WM_CTLCOLORSTATIC | WM_CTLCOLOREDIT | WM_CTLCOLORLISTBOX => {
            SetTextColor(w as HDC, app.fg());
            let color = if l as HWND == app.tabs
                || l as HWND == app.device
                    && client_width(app.hwnd, app.dpi) >= ui::SHELL_BREAKPOINT
            {
                app.palette().sidebar
            } else if [app.search, app.input, app.body].contains(&(l as HWND)) {
                app.palette().surface
            } else {
                app.bg()
            };
            SetBkColor(w as HDC, color);
            SetDCBrushColor(w as HDC, color);
            GetStockObject(DC_BRUSH) as isize
        }
        WM_DROPFILES => {
            let drop = w as HDROP;
            let count = DragQueryFileW(drop, u32::MAX, null_mut(), 0);
            let mut paths = vec![];
            for i in 0..count.min(64) {
                let len = DragQueryFileW(drop, i, null_mut(), 0);
                let mut b = vec![0u16; len as usize + 1];
                DragQueryFileW(drop, i, b.as_mut_ptr(), b.len() as u32);
                paths.push(PathBuf::from(String::from_utf16_lossy(&b[..len as usize])));
            }
            DragFinish(drop);
            app.add_files(paths);
            0
        }
        WM_TRAY => {
            if l as u32 == WM_LBUTTONDBLCLK {
                ShowWindow(hwnd, SW_SHOW);
                SetForegroundWindow(hwnd);
            } else if l as u32 == NIN_BALLOONUSERCLICK {
                ShowWindow(hwnd, SW_SHOW);
                SetForegroundWindow(hwnd);
                app.navigate(1);
            } else if l as u32 == WM_RBUTTONUP {
                app.tray_menu();
            }
            0
        }
        WM_CLOSE => {
            if app.demo || app.exiting {
                DestroyWindow(hwnd);
            } else {
                ShowWindow(hwnd, SW_HIDE);
            }
            0
        }
        WM_DESTROY => {
            KillTimer(hwnd, 1);
            Shell_NotifyIconW(NIM_DELETE, &app.tray);
            if !app.advanced.is_null() {
                DestroyWindow(app.advanced);
            }
            for hwnd in [app.phone_window, app.messages_window] {
                if !hwnd.is_null() {
                    DestroyWindow(hwnd);
                }
            }
            app.engine.take();
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(hwnd, message, w, l),
    }
}

unsafe extern "system" fn command_procedure(
    hwnd: HWND,
    message: u32,
    w: WPARAM,
    l: LPARAM,
) -> LRESULT {
    if message == WM_NCCREATE {
        SetWindowLongPtrW(
            hwnd,
            GWLP_USERDATA,
            (*(l as *const CREATESTRUCTW)).lpCreateParams as isize,
        );
    }
    let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut App;
    if ptr.is_null() {
        return DefWindowProcW(hwnd, message, w, l);
    }
    let app = &mut *ptr;
    match message {
        WM_CREATE => {
            let make = |class: &str, title: &str, id: usize, x, y, width, height, style: u32| {
                let h = CreateWindowExW(
                    0,
                    wide(class).as_ptr(),
                    wide(title).as_ptr(),
                    WS_CHILD | WS_VISIBLE | style,
                    app.scale(x),
                    app.scale(y),
                    app.scale(width),
                    app.scale(height),
                    hwnd,
                    id as HMENU,
                    GetModuleHandleW(null()),
                    null(),
                );
                SendMessageW(h, WM_SETFONT, app.font as usize, 1);
                h
            };
            make(
                "STATIC",
                "Send an explicit command to the selected phone.",
                0,
                20,
                18,
                590,
                24,
                0,
            );
            make(
                "STATIC",
                "Feature (for example media, sms, call_control)",
                0,
                20,
                58,
                590,
                20,
                0,
            );
            make(
                "EDIT",
                "media",
                ID_ADV_FEATURE,
                20,
                82,
                590,
                28,
                WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL as u32,
            );
            make(
                "STATIC",
                "Action / companion method",
                0,
                20,
                123,
                590,
                20,
                0,
            );
            make(
                "EDIT",
                "refresh",
                ID_ADV_ACTION,
                20,
                147,
                590,
                28,
                WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL as u32,
            );
            make("STATIC", "Arguments (JSON object)", 0, 20, 190, 590, 20, 0);
            make(
                "EDIT",
                "{}",
                ID_ADV_JSON,
                20,
                214,
                590,
                150,
                WS_TABSTOP | WS_BORDER | ES_MULTILINE as u32 | ES_WANTRETURN as u32 | WS_VSCROLL,
            );
            make(
                "BUTTON",
                "Run command",
                ID_RUN_COMMAND,
                20,
                382,
                130,
                30,
                WS_TABSTOP,
            );
            make(
                "STATIC",
                "Results and validation errors appear in the main window.",
                0,
                165,
                387,
                445,
                26,
                0,
            );
            0
        }
        WM_COMMAND if w & 0xffff == ID_RUN_COMMAND => {
            if app.demo {
                app.set_status("Preview · commands are disabled");
                return 0;
            }
            let feature = get_text(GetDlgItem(hwnd, ID_ADV_FEATURE as i32));
            let action = get_text(GetDlgItem(hwnd, ID_ADV_ACTION as i32));
            let source = get_text(GetDlgItem(hwnd, ID_ADV_JSON as i32));
            match serde_json::from_str::<Value>(&source) {
                Ok(data) if data.is_object() => {
                    let mut req = if feature == "sms" || feature == "call_control" {
                        rpc(&feature, &action, data)
                    } else {
                        request(&feature, &action, data)
                    };
                    req["__inspector"] = json!(true);
                    app.send(req);
                }
                _ => {
                    MessageBoxW(
                        hwnd,
                        wide("Arguments must be a valid JSON object.").as_ptr(),
                        wide("Invalid command").as_ptr(),
                        MB_OK | MB_ICONWARNING,
                    );
                }
            }
            0
        }
        WM_CTLCOLORSTATIC | WM_CTLCOLOREDIT => {
            SetTextColor(w as HDC, app.fg());
            SetBkColor(w as HDC, app.bg());
            app.brush as isize
        }
        WM_ERASEBKGND => {
            let mut r: RECT = zeroed();
            GetClientRect(hwnd, &mut r);
            FillRect(w as HDC, &r, app.brush);
            1
        }
        WM_CLOSE => {
            app.advanced = null_mut();
            DestroyWindow(hwnd);
            0
        }
        _ => DefWindowProcW(hwnd, message, w, l),
    }
}

fn main() {
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let args: Vec<_> = std::env::args().collect();
        let mut app = Box::new(App::new(&args));
        let instance = GetModuleHandleW(null());
        let _mutex = if !app.demo && app.integration.is_none() {
            let h = CreateMutexW(null(), 0, wide("Local\\Unity.Native.Desktop").as_ptr());
            if !h.is_null() && GetLastError() == ERROR_ALREADY_EXISTS {
                let window = FindWindowW(wide(CLASS).as_ptr(), null());
                if !window.is_null() {
                    ShowWindow(window, SW_SHOW);
                    SetForegroundWindow(window);
                    PostMessageW(window, WM_ACTION, ID_PAGE + app.page, 0);
                }
                CloseHandle(h);
                return;
            }
            h
        } else {
            null_mut()
        };
        let icc = INITCOMMONCONTROLSEX {
            dwSize: size_of::<INITCOMMONCONTROLSEX>() as u32,
            dwICC: ICC_LISTVIEW_CLASSES | ICC_TAB_CLASSES | ICC_BAR_CLASSES | ICC_STANDARD_CLASSES,
        };
        InitCommonControlsEx(&icc);
        let main_class_name = wide(CLASS);
        let class = WNDCLASSEXW {
            cbSize: size_of::<WNDCLASSEXW>() as u32,
            lpfnWndProc: Some(procedure),
            hInstance: instance,
            hCursor: LoadCursorW(null_mut(), IDC_ARROW),
            hIcon: LoadIconW(instance, make_int_resource(1)),
            hIconSm: LoadIconW(instance, make_int_resource(1)),
            lpszClassName: main_class_name.as_ptr(),
            ..zeroed()
        };
        RegisterClassExW(&class);
        let cname = wide("Unity.Rust.Command");
        let command_class = WNDCLASSEXW {
            lpfnWndProc: Some(command_procedure),
            lpszClassName: cname.as_ptr(),
            ..class
        };
        RegisterClassExW(&command_class);
        let title = if app.demo {
            "Unity — Preview"
        } else {
            "Unity"
        };
        let hwnd = CreateWindowExW(
            WS_EX_APPWINDOW,
            wide(CLASS).as_ptr(),
            wide(title).as_ptr(),
            WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
            CW_USEDEFAULT,
            CW_USEDEFAULT,
            1180,
            880,
            null_mut(),
            null_mut(),
            instance,
            app.as_mut() as *mut _ as *const _,
        );
        if hwnd.is_null() {
            MessageBoxW(
                null_mut(),
                wide(&format!(
                    "Could not create the Unity window (Windows error {}).",
                    GetLastError()
                ))
                .as_ptr(),
                wide("Unity").as_ptr(),
                MB_OK | MB_ICONERROR,
            );
            return;
        }
        if app.smoke.is_none()
            && app.integration.is_none()
            && !args.iter().any(|a| a == "--background")
        {
            if app.page == 8 || app.page == 9 {
                app.open_companion(
                    if app.page == 8 {
                        companion::Kind::Phone
                    } else {
                        companion::Kind::Messages
                    },
                    false,
                );
            } else {
                ShowWindow(hwnd, SW_SHOW);
                UpdateWindow(hwnd);
            }
        }
        let accel = [
            ACCEL {
                fVirt: FVIRTKEY | FCONTROL,
                key: 'F' as u16,
                cmd: 600,
            },
            ACCEL {
                fVirt: FVIRTKEY | FCONTROL,
                key: 'P' as u16,
                cmd: ID_PAIR as u16,
            },
            ACCEL {
                fVirt: FVIRTKEY | FCONTROL,
                key: 'Q' as u16,
                cmd: ID_QUIT as u16,
            },
            ACCEL {
                fVirt: FVIRTKEY,
                key: 0x74,
                cmd: ID_REFRESH as u16,
            },
        ];
        let accelerator = CreateAcceleratorTableW(accel.as_ptr(), accel.len() as i32);
        let mut msg: MSG = zeroed();
        while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
            if companion::dialog(app.phone_window, &msg)
                || companion::dialog(app.messages_window, &msg)
            {
                continue;
            }
            if msg.message == WM_COMMAND && msg.wParam & 0xffff == 600 {
                SetFocus(app.search);
                continue;
            }
            if TranslateAcceleratorW(hwnd, accelerator, &msg) != 0 {
                continue;
            }
            if !app.advanced.is_null() && IsDialogMessageW(app.advanced, &msg) != 0 {
                continue;
            }
            if IsDialogMessageW(hwnd, &msg) == 0 {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
        DestroyAcceleratorTable(accelerator);
        if app.row_spacing != 0 {
            ImageList_Destroy(app.row_spacing);
        }
        for h in [app.font, app.heading_font, app.small_font, app.brush] {
            if !h.is_null() {
                DeleteObject(h);
            }
        }
        if !_mutex.is_null() {
            CloseHandle(_mutex);
        }
    }
}
