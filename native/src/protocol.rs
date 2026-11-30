//! Compatibility-critical protocol v1 primitives, independent of transport.
use hmac::{Hmac, Mac};
use serde_json::Value;
use sha2::Sha256;
use std::{collections::HashSet, io};

pub const MAX_TEXT: usize = 65_536;
pub const MAX_FILE: u64 = 64 * 1024 * 1024;
fn invalid(message: &'static str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, message)
}
pub fn is_hex(s: &str, length: usize) -> bool {
    s.len() == length
        && s.bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
}
pub fn proof(secret: &str, id: &str, nonce: &str) -> io::Result<String> {
    if !is_hex(secret, 64) || !is_hex(id, 32) || !is_hex(nonce, 64) {
        return Err(invalid("Invalid authentication values"));
    }
    let mut key = [0u8; 32];
    for (i, pair) in secret.as_bytes().as_chunks::<2>().0.iter().enumerate() {
        let digit = |c: u8| {
            if c.is_ascii_digit() {
                c - b'0'
            } else {
                c - b'a' + 10
            }
        };
        key[i] = (digit(pair[0]) << 4) | digit(pair[1]);
    }
    let mut mac = Hmac::<Sha256>::new_from_slice(&key).map_err(|_| invalid("Invalid secret"))?;
    key.fill(0);
    mac.update(format!("unity-v1:{id}:{nonce}").as_bytes());
    Ok(mac
        .finalize()
        .into_bytes()
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect())
}
pub fn valid_name(name: &str) -> bool {
    if name.trim().is_empty()
        || name.len() > 255
        || matches!(name, "." | "..")
        || name.ends_with(['.', ' '])
        || name.chars().any(|c| c < ' ' || "<>:\"/\\|?*".contains(c))
    {
        return false;
    }
    let stem = name.split('.').next().unwrap_or("").to_ascii_uppercase();
    if matches!(
        stem.as_str(),
        "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
    ) {
        return false;
    }
    !(stem.len() == 4
        && (stem.starts_with("COM") || stem.starts_with("LPT"))
        && stem.as_bytes()[3].is_ascii_digit())
}
pub fn validate_hello(hello: &Value) -> io::Result<()> {
    if hello["version"].as_i64() != Some(1)
        || !is_hex(hello["device_id"].as_str().unwrap_or(""), 32)
    {
        return Err(invalid("Unsupported version or invalid identity"));
    }
    let name = hello["name"]
        .as_str()
        .ok_or_else(|| invalid("Invalid phone name"))?;
    if name.is_empty() || name.len() > 128 || name.chars().any(char::is_control) {
        return Err(invalid("Invalid phone name"));
    }
    let caps = hello["capabilities"]
        .as_array()
        .ok_or_else(|| invalid("Expected capabilities"))?;
    if caps.len() > 32 {
        return Err(invalid("Too many capabilities"));
    }
    let mut ids = HashSet::new();
    for c in caps {
        let id = c["id"].as_str().unwrap_or("");
        let status = c["status"].as_str().unwrap_or("");
        if !c.is_object()
            || id.is_empty()
            || id.len() > 64
            || !ids.insert(id)
            || c["reason"].as_str().unwrap_or("").len() > 512
            || !matches!(
                status,
                "available"
                    | "permission_required"
                    | "user_action_required"
                    | "unsupported"
                    | "disabled"
            )
        {
            return Err(invalid("Invalid capability"));
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn android_hmac_vector() {
        assert_eq!(
            proof(
                &"01".repeat(32),
                "0123456789abcdef0123456789abcdef",
                &"02".repeat(32)
            )
            .unwrap(),
            "132b32a231e9d461c7946c07250e35cc38aaf226f6b9a29b2c58268b8b727272"
        );
        assert!(proof(
            &"AA".repeat(32),
            "0123456789abcdef0123456789abcdef",
            &"02".repeat(32)
        )
        .is_err());
    }
    #[test]
    fn filenames_reject_windows_traversal_and_devices() {
        for bad in [
            "../a", "a\\b", "CON.txt", "NUL", "LPT1.txt", "a:stream", "a.", "a ", "..", "/a",
            "a\u{1}",
        ] {
            assert!(!valid_name(bad), "{bad}");
        }
        assert!(valid_name("தமிழ்.pdf"));
        assert!(!valid_name(&"é".repeat(128)));
    }
    #[test]
    fn hello_rejects_duplicate_capabilities() {
        let c = json!({"id":"battery","status":"available"});
        let mut hello = json!({"version":1,"device_id":"0123456789abcdef0123456789abcdef","name":"Phone","capabilities":[c.clone()]});
        assert!(validate_hello(&hello).is_ok());
        hello["capabilities"] = json!([c.clone(), c]);
        assert!(validate_hello(&hello).is_err());
    }
}
