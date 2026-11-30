use serde_json::Value;

/// A failed or uncertain submission retains both editor text and retry nonce.
pub fn submitted(result: &Value) -> bool {
    !matches!(
        result["state"].as_str(),
        Some("submission_unknown" | "failed")
    )
}

/// Do not replace text that was edited, or belongs to a different recipient,
/// while an asynchronous shared-draft request was in flight.
pub fn draft_is_current(request: &Value, recipient: &str, body: &str) -> bool {
    request["data"]["address"].as_str() == Some(recipient)
        && request["__body"].as_str() == Some(body)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn uncertain_or_failed_submission_retains_the_draft() {
        assert!(!submitted(&json!({"state":"failed"})));
        assert!(!submitted(&json!({"state":"submission_unknown"})));
        assert!(submitted(&json!({"state":"submitted"})));
    }
    #[test]
    fn late_draft_never_overwrites_new_edits_or_another_recipient() {
        let request = json!({"data":{"address":"123"},"__body":""});
        assert!(draft_is_current(&request, "123", ""));
        assert!(!draft_is_current(&request, "456", ""));
        assert!(!draft_is_current(&request, "123", "new text"));
    }
}
