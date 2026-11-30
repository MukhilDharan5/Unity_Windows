use crate::pages::{items, text};
use serde_json::Value;
use std::collections::{HashMap, HashSet};

#[derive(Default)]
pub struct Alerts {
    previous: HashMap<String, HashSet<String>>,
}
impl Alerts {
    /// Initial snapshots establish a baseline; only later notification IDs alert.
    pub fn update(&mut self, devices: &Value) -> Vec<(String, String)> {
        let mut live = HashSet::new();
        let mut result = Vec::new();
        for device in items(devices) {
            let id = text(&device, "id");
            if id.is_empty() || items(&device["links"]).is_empty() {
                continue;
            }
            live.insert(id.clone());
            let notifications = items(&device["state"]["notifications"]);
            let current: HashSet<String> = notifications
                .iter()
                .map(|v| text(v, "id"))
                .filter(|v| !v.is_empty())
                .take(512)
                .collect();
            if let Some(previous) = self.previous.get(&id) {
                for n in notifications.iter().take(512) {
                    let key = text(n, "id");
                    if key.is_empty() || previous.contains(&key) || n["alert"] == false {
                        continue;
                    }
                    let title = if text(n, "app_name").is_empty() {
                        "Phone notification".into()
                    } else {
                        text(n, "app_name")
                    };
                    let heading = text(n, "title");
                    let body = text(n, "text");
                    result.push((
                        title,
                        if heading.is_empty() {
                            body
                        } else if body.is_empty() {
                            heading
                        } else {
                            format!("{heading}: {body}")
                        },
                    ));
                }
            }
            self.previous.insert(id, current);
        }
        self.previous.retain(|id, _| live.contains(id));
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn only_new_alertable_items_trigger_and_disconnect_resets_baseline() {
        let mut alerts = Alerts::default();
        let mut devices = json!([{"id":"p","links":["lan"],"state":{"notifications":{"1":{"id":"1","app_name":"Mail","title":"Hello","text":"Body"}}}}]);
        assert!(alerts.update(&devices).is_empty());
        assert!(alerts.update(&devices).is_empty());
        devices[0]["state"]["notifications"]["2"] =
            json!({"id":"2","app_name":"Mail","title":"New","text":"Update"});
        assert_eq!(
            alerts.update(&devices),
            vec![("Mail".into(), "New: Update".into())]
        );
        assert!(alerts.update(&devices).is_empty());
        devices[0]["state"]["notifications"]["3"] = json!({"id":"3","alert":false});
        assert!(alerts.update(&devices).is_empty());
        alerts.update(&json!([]));
        assert!(alerts.update(&devices).is_empty());
    }
}
