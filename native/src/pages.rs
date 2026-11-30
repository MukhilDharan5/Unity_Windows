use serde_json::{json, Value};

pub const PAGES: [&str; 11] = [
    "Overview",
    "Notifications",
    "Files",
    "Photos",
    "Connectivity",
    "Media",
    "Remote Control",
    "Firefox",
    "Phone",
    "Messages",
    "Settings",
];
pub fn text(value: &Value, key: &str) -> String {
    match &value[key] {
        Value::String(v) => v.clone(),
        Value::Null => String::new(),
        v => v.to_string(),
    }
}
pub fn view_generation(device: &Value) -> String {
    device["view_generation"]
        .as_str()
        .map(str::to_owned)
        .unwrap_or_else(|| text(device, "generation"))
}
pub fn items(value: &Value) -> Vec<Value> {
    match value {
        Value::Array(v) => v.clone(),
        Value::Object(v) => v.values().cloned().collect(),
        _ => vec![],
    }
}
pub fn entries(value: &Value) -> Vec<Value> {
    if value.is_array() {
        items(value)
    } else {
        items(&value["items"])
    }
}
pub fn size(bytes: u64) -> String {
    if bytes >= 1_048_576 {
        format!("{:.1} MB", bytes as f64 / 1_048_576.0)
    } else if bytes >= 1024 {
        format!("{:.1} KB", bytes as f64 / 1024.0)
    } else {
        format!("{bytes} B")
    }
}
#[derive(Clone, Debug)]
pub struct Row {
    pub cells: Vec<String>,
    pub data: Value,
}
impl Row {
    pub fn new(cells: &[&str], data: Value) -> Self {
        Self {
            cells: cells.iter().map(|s| s.to_string()).collect(),
            data,
        }
    }
}
pub struct Page {
    pub columns: Vec<(&'static str, i32)>,
    pub rows: Vec<Row>,
    pub subtitle: String,
    pub actions: Vec<&'static str>,
    pub input: &'static str,
    pub body: &'static str,
}
pub fn model(
    page: usize,
    snapshot: &Value,
    device: &Value,
    cache: &Value,
    files: &[String],
) -> Page {
    let state = &device["state"];
    let mut p = Page {
        columns: vec![("Name", 250), ("Value", 220), ("Details", 330)],
        rows: vec![],
        subtitle: String::new(),
        actions: vec![],
        input: "",
        body: "",
    };
    match page {
        0 => {
            p.subtitle = "Connection, phone status, and everyday actions.".into();
            p.actions = vec![
                "Find phone",
                "Stop ringing",
                "Share URL",
                "Copy fingerprint",
            ];
            p.input = "Web address to share (https://…)";
            let links = items(&device["links"])
                .iter()
                .filter_map(Value::as_str)
                .map(|s| {
                    if s == "lan" {
                        "Wi-Fi / LAN"
                    } else if s == "bluetooth" {
                        "Bluetooth"
                    } else {
                        s
                    }
                })
                .collect::<Vec<_>>()
                .join(" + ");
            let battery = if state["battery"]["level"].is_number() {
                format!("{}%", state["battery"]["level"])
            } else {
                "Unavailable".into()
            };
            for (name, value, hint) in [
                (
                    "Connection",
                    if links.is_empty() {
                        "Disconnected".into()
                    } else {
                        links
                    },
                    "TLS 1.3 · local network or Bluetooth".into(),
                ),
                (
                    "Battery",
                    battery,
                    if state["battery"]["charging"] == true {
                        "Charging".into()
                    } else {
                        "Phone reported telemetry".into()
                    },
                ),
                (
                    "Network",
                    text(&state["network"], "kind"),
                    text(&state["network"], "operator"),
                ),
                (
                    "Clipboard",
                    text(&state["clipboard"], "text"),
                    "Tools → Send clipboard text shares with the selected phone".into(),
                ),
                (
                    "Received URL",
                    text(&state["urls"], "url"),
                    "Select and use Open selected in the Device menu".into(),
                ),
                (
                    "Windows service",
                    text(snapshot, "status"),
                    text(snapshot, "tls"),
                ),
                (
                    "Bluetooth",
                    text(snapshot, "bluetooth"),
                    "Data transport is separate from Bluetooth audio".into(),
                ),
            ] {
                p.rows.push(Row::new(
                    &[name, &value, &hint],
                    json!({"name":name,"value":value}),
                ));
            }
        }
        1 => {
            p.subtitle = "Notifications shared by your phone. Select a row to respond.".into();
            p.columns = vec![("Application", 170), ("Title", 230), ("Message", 380)];
            p.actions = vec!["Refresh", "Dismiss", "Reply", "Run action"];
            p.input = "Reply text";
            for n in items(&state["notifications"]) {
                p.rows.push(Row::new(
                    &[&text(&n, "app_name"), &text(&n, "title"), &text(&n, "text")],
                    n,
                ));
            }
        }
        2 => {
            p.subtitle = "Send files up to 64 MB, or browse the folder approved on Android.".into();
            p.columns = vec![
                ("Name", 260),
                ("Type / status", 160),
                ("Location / size", 380),
            ];
            p.actions = vec![
                "Choose files…",
                "Send selected",
                "Browse phone",
                "Open / download",
                "Received folder",
            ];
            for path in files {
                let name = std::path::Path::new(path)
                    .file_name()
                    .unwrap_or_default()
                    .to_string_lossy();
                p.rows.push(Row::new(
                    &[&name, "Ready to send", path],
                    json!({"path":path,"local":true}),
                ));
            }
            for n in items(&cache["entries"]) {
                p.rows.push(Row::new(
                    &[
                        &text(&n, "name"),
                        if n["directory"] == true {
                            "Folder"
                        } else {
                            "File"
                        },
                        &size(n["size"].as_u64().unwrap_or(0)),
                    ],
                    n,
                ));
            }
        }
        3 => {
            p.subtitle = "Phone photo library. Originals are verified before being saved.".into();
            p.columns = vec![("Name", 280), ("Media type", 190), ("Size", 140)];
            p.actions = vec!["Refresh", "Preview", "Download original", "Received folder"];
            for n in items(&cache["items"]) {
                p.rows.push(Row::new(
                    &[
                        &text(&n, "name"),
                        &text(&n, "mime"),
                        &size(n["size"].as_u64().unwrap_or(0)),
                    ],
                    n,
                ));
            }
        }
        4 => {
            p.subtitle = "Wi-Fi, phone hotspot, and the Windows Bluetooth audio receiver.".into();
            p.columns = vec![
                ("Connection", 270),
                ("State", 200),
                ("Address / details", 340),
            ];
            p.actions = vec![
                "Refresh",
                "Hotspot on",
                "Hotspot off",
                "Connect audio",
                "Disconnect audio",
                "Restart Bluetooth",
                "Disconnect device",
                "Tethering settings",
            ];
            let c = &state["phone_connectivity"];
            p.rows.push(Row::new(
                &[
                    "Mobile hotspot",
                    &text(c, "hotspot_enabled"),
                    &text(c, "reason"),
                ],
                json!({}),
            ));
            p.rows.push(Row::new(
                &[
                    "Windows Bluetooth audio",
                    &text(snapshot, "bluetooth_audio"),
                    "Cellular call audio remains on Android",
                ],
                json!({}),
            ));
            for n in items(&c["devices"]) {
                p.rows.push(Row::new(
                    &[
                        &text(&n, "name"),
                        "Connected to phone",
                        &text(&n, "address"),
                    ],
                    n,
                ));
            }
            for n in items(cache) {
                p.rows.push(Row::new(
                    &[&text(&n, "name"), "Paired Windows phone", &text(&n, "id")],
                    n,
                ));
            }
        }
        5 => {
            p.subtitle =
                "Select a phone or Windows player. Commands stay bound to that session.".into();
            p.columns = vec![
                ("Title", 260),
                ("Artist", 170),
                ("Player / source", 210),
                ("Playback", 130),
            ];
            p.actions = vec![
                "Refresh",
                "Previous",
                "Play",
                "Pause",
                "Next",
                "Seek",
                "Set volume",
            ];
            p.input = "Seek position in milliseconds, or volume from 0–100";
            for feature in ["media", "desktop_media"] {
                for mut n in items(&state[feature]["players"]) {
                    n["origin"] = json!(if feature == "desktop_media" {
                        "desktop"
                    } else {
                        "phone"
                    });
                    p.rows.push(Row::new(
                        &[
                            &text(&n, "title"),
                            &text(&n, "artist"),
                            &format!("{} · {}", text(&n, "app"), text(&n, "origin")),
                            if n["playing"] == true {
                                "Playing"
                            } else {
                                "Paused"
                            },
                        ],
                        n,
                    ));
                }
            }
        }
        6 => {
            p.subtitle = "Phone screen, Windows screen sharing, audio, and remote input.".into();
            p.columns = vec![("Feature", 260), ("Status", 200), ("Details", 350)];
            p.actions = vec![
                "Phone screen",
                "Stop screen",
                "Share Windows",
                "Stop sharing",
                "Stream PC audio",
                "Play phone audio",
                "Stop audio",
                "Send text",
                "Lock phone",
                "Normal",
                "Vibrate",
                "Silent",
                "DND on",
                "DND off",
            ];
            p.input = "Text to type on your phone using Unity IME";
            for (feature, name) in [
                ("scrcpy", "Phone screen (scrcpy)"),
                ("screen", "Screen sharing"),
                ("audio", "Audio streaming"),
                ("remote_input", "Phone input"),
                ("unlock", "Phone wake and unlock"),
            ] {
                p.rows.push(Row::new(
                    &[
                        name,
                        &text(&state[feature], "state"),
                        &text(&state[feature], "error"),
                    ],
                    state[feature].clone(),
                ));
            }
            for display in items(&snapshot["displays"]) {
                let name = display.as_str().unwrap_or("");
                p.rows.push(Row::new(
                    &[name, "Windows display", "Select to share this display"],
                    json!({"display":name}),
                ));
            }
        }
        7 => {
            p.subtitle = "Session Continuity profiles received from the Firefox extension.".into();
            p.columns = vec![("Profile", 220), ("Windows / tabs", 200), ("Status", 380)];
            p.actions = vec![
                "Toggle integration",
                "Restore selected",
                "Register extension",
            ];
            for n in items(&snapshot["firefox"]["profiles"]) {
                p.rows.push(Row::new(
                    &[
                        &text(&n, "id"),
                        &text(&n["summary"], "tabCount"),
                        &text(&n, "last_result"),
                    ],
                    n,
                ));
            }
        }
        8 => {
            p.subtitle = "Unity Phone · Android owns calls, contacts, and audio routes.".into();
            p.columns = vec![
                ("Name / number", 250),
                ("Number / status", 250),
                ("Details", 280),
            ];
            p.actions = vec![
                "Recents",
                "Contacts",
                "Favorites",
                "Call",
                "Answer",
                "End call",
                "Hold / resume",
                "Reject call",
                "Mute / unmute",
                "Search contacts",
                "Favorite / unstar",
                "Edit on phone",
                "Message",
            ];
            p.input = "Phone number (or select a contact / recent call)";
            for n in entries(cache) {
                p.rows.push(Row::new(
                    &[&text(&n, "name"), &text(&n, "number"), &text(&n, "label")],
                    n,
                ));
            }
            for n in items(&state["call_control"]["phone_state"]["calls"]) {
                p.rows.push(Row::new(
                    &[&text(&n, "name"), &text(&n, "number"), &text(&n, "status")],
                    n,
                ));
            }
        }
        9 => {
            p.subtitle = "Unity Messages · SMS through Android. Carrier charges may apply.".into();
            p.columns = vec![
                ("Sender / recipient", 230),
                ("Message", 390),
                ("State", 140),
            ];
            p.actions = vec![
                "Inbox",
                "Open thread",
                "Send SMS",
                "Mark read",
                "Archive",
                "Load more",
                "Save draft",
                "New message",
                "Pin / unpin",
                "Mute / unmute",
                "Delete thread",
                "Search messages",
            ];
            p.input = "Recipient phone number (select a conversation to fill)";
            p.body = "Message text (SMS only)";
            for n in entries(cache) {
                let address = text(&n, "address");
                let title = text(&n, "name");
                let body = if n["body"].is_string() {
                    text(&n, "body")
                } else if n["preview"].is_string() {
                    text(&n, "preview")
                } else {
                    text(&n, "snippet")
                };
                p.rows.push(Row::new(
                    &[
                        if title.is_empty() { &address } else { &title },
                        &body,
                        if n["unread"] == true { "Unread" } else { "" },
                    ],
                    n,
                ));
            }
        }
        _ => {
            p.subtitle = "Pairing, appearance, permissions, and local-only preferences.".into();
            p.columns = vec![("Setting / feature", 260), ("Value", 230), ("Details", 330)];
            p.actions = vec![
                "Pair a device",
                "Approve",
                "Decline",
                "Toggle selected",
                "Copy fingerprint",
                "Disconnect",
                "Unpair",
            ];
            for n in items(&snapshot["pending"]) {
                p.rows.push(Row::new(
                    &[
                        &text(&n, "name"),
                        "Awaiting approval",
                        &format!("{} seconds · {}", text(&n, "seconds"), text(&n, "id")),
                    ],
                    json!({"pending":n}),
                ));
            }
            let mut setting = |key: &str, name: &str, value: String, detail: &str| {
                p.rows.push(Row::new(
                    &[name, &value, detail],
                    json!({"setting":key,"enabled":value=="Enabled"}),
                ));
            };
            setting(
                "appearance",
                "Appearance",
                "Light / dark".into(),
                "Toggle the native interface theme",
            );
            setting(
                "startup",
                "Start at sign-in",
                "Windows preference".into(),
                "Starts Unity in the notification area",
            );
            for (key, name, enabled, detail) in [
                (
                    "collection",
                    "Collect local device data",
                    snapshot["collection"] == true,
                    "Off by default; 30-minute local CSV, no upload",
                ),
                (
                    "firefox",
                    "Firefox extension",
                    snapshot["firefox"]["enabled"] == true,
                    "Requires the Session Continuity native host",
                ),
                (
                    "automation",
                    "Local automation API",
                    snapshot["automation"] == true,
                    "Allow same-user programs to read device state",
                ),
                (
                    "automation_control",
                    "Local automation controls",
                    snapshot["automation_control"] == true,
                    "Allow same-user commands and file sending",
                ),
                (
                    "unattended",
                    "Unattended Windows screen sharing",
                    device["unattended"] == true,
                    "Allows this phone to start viewing and controlling Windows",
                ),
            ] {
                setting(
                    key,
                    name,
                    if enabled { "Enabled" } else { "Disabled" }.into(),
                    detail,
                );
            }
            setting(
                "fingerprint",
                "Certificate SHA-256",
                text(snapshot, "fingerprint"),
                "Compare the full fingerprint on Android before pairing",
            );
            setting(
                "address",
                "Computer address",
                items(&snapshot["addresses"])
                    .iter()
                    .filter_map(Value::as_str)
                    .collect::<Vec<_>>()
                    .join(" · "),
                &format!("TCP port {}", text(snapshot, "port")),
            );
            for c in items(&device["capabilities"]) {
                let feature = text(&c, "id");
                let disabled = items(&device["disabled"]).contains(&json!(feature));
                let status = if disabled {
                    "Disabled".into()
                } else {
                    text(&c, "status")
                };
                p.rows.push(Row::new(
                    &[&feature, &status, &text(&c, "reason")],
                    json!({"policy":feature,"enabled":!disabled}),
                ));
            }
        }
    }
    p
}
pub fn demo() -> Value {
    let caps: Vec<Value> = [
        "battery",
        "network",
        "notifications",
        "notification_actions",
        "clipboard",
        "files",
        "photos",
        "browsing",
        "urls",
        "media",
        "sound",
        "find",
        "screen",
        "scrcpy",
        "audio",
        "remote_input",
        "sms",
        "call_control",
    ]
    .iter()
    .map(|id| json!({"id":id,"status":"available"}))
    .collect();
    json!({"status":"Preview · network listeners are off", "port":17161,"tls":"TLS 1.3","fingerprint":"Preview — no real device identity","addresses":["192.168.1.42"],"bluetooth":"Preview · not connected","bluetooth_audio":"Disconnected","firefox":{"enabled":false,"profiles":[]},"devices":[{"id":"preview","name":"Android phone","links":["lan"],"capabilities":caps,"disabled":[],"state":{
        "battery":{"level":78,"charging":false,"remaining_seconds":16200},"network":{"kind":"Wi-Fi","operator":"Home network","signal":4},
        "notifications":{"1":{"id":"1","app_name":"Calendar","title":"Design review","text":"Today at 14:00 · Product team","actions":[]},"2":{"id":"2","app_name":"Unity","title":"Your devices, together","text":"This preview uses sample data. Commands are disabled.","actions":[]}},
        "media":{"players":[{"session":"preview","track_id":"1","title":"A moment of focus","artist":"Sample media","album":"Preview library","app":"Music","playing":true,"position":42000,"duration":216000}]},
        "phone_connectivity":{"hotspot_enabled":false,"devices":[{"name":"Wireless headphones","address":"Preview device"}]},"screen":{"state":"Stopped"},"audio":{"state":"Stopped"},"clipboard":{"text":"Your clipboard, across devices"}
    }}]})
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn all_pages_render_disconnected_and_demo() {
        for snapshot in [json!({}), demo()] {
            for page in 0..PAGES.len() {
                let p = model(page, &snapshot, &snapshot["devices"][0], &Value::Null, &[]);
                assert!(!p.columns.is_empty());
                assert!(!p.subtitle.is_empty());
                for row in p.rows {
                    assert_eq!(row.cells.len(), p.columns.len());
                }
            }
        }
    }
    #[test]
    fn capability_policy_is_preserved() {
        let mut s = demo();
        s["devices"][0]["disabled"] = json!(["screen"]);
        let p = model(10, &s, &s["devices"][0], &Value::Null, &[]);
        let row = p
            .rows
            .iter()
            .find(|r| r.data["policy"] == "screen")
            .unwrap();
        assert_eq!(row.cells[1], "Disabled");
        assert_eq!(row.data["enabled"], false);
    }
}
