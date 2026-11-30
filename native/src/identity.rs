//! Read and write the existing DPAPI-protected identity format.
//!
//! This module does not create identities. A damaged or absent store is an
//! error, so adopting it cannot silently replace a phone's certificate pin.
use crate::protocol::is_hex;
use serde_json::Value;
use std::{
    collections::HashSet,
    fs::{self, OpenOptions},
    io::{self, Write},
    os::windows::ffi::OsStrExt,
    path::{Path, PathBuf},
    ptr::{null, null_mut},
    sync::atomic::{AtomicU64, Ordering},
};
use windows_sys::Win32::{
    Foundation::LocalFree,
    Security::Cryptography::{
        CryptProtectData, CryptUnprotectData, CRYPTPROTECT_UI_FORBIDDEN, CRYPT_INTEGER_BLOB,
    },
    Storage::FileSystem::{MoveFileExW, MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH},
};

const MAX_STORE: usize = 8 * 1024 * 1024;
static NEXT_FILE: AtomicU64 = AtomicU64::new(0);
fn invalid(s: &'static str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, s)
}
fn wide(path: &Path) -> Vec<u16> {
    path.as_os_str().encode_wide().chain(Some(0)).collect()
}
fn protect(input: &[u8], encrypt: bool) -> io::Result<Vec<u8>> {
    if input.is_empty() || input.len() > MAX_STORE {
        return Err(invalid("Invalid identity size"));
    }
    let input = CRYPT_INTEGER_BLOB {
        cbData: input.len() as u32,
        pbData: input.as_ptr() as *mut u8,
    };
    let mut output = CRYPT_INTEGER_BLOB {
        cbData: 0,
        pbData: null_mut(),
    };
    let description: Vec<u16> = "Unity Windows".encode_utf16().chain(Some(0)).collect();
    let ok = unsafe {
        if encrypt {
            CryptProtectData(
                &input,
                description.as_ptr(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        } else {
            CryptUnprotectData(
                &input,
                null_mut(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        }
    };
    if ok == 0 {
        return Err(io::Error::last_os_error());
    }
    let result = if output.pbData.is_null() || output.cbData as usize > MAX_STORE {
        Err(invalid("Invalid DPAPI output"))
    } else {
        Ok(unsafe { std::slice::from_raw_parts(output.pbData, output.cbData as usize) }.to_vec())
    };
    unsafe {
        if !output.pbData.is_null() {
            LocalFree(output.pbData.cast());
        }
    }
    result
}
fn validate(value: &Value) -> io::Result<()> {
    if !value.is_object()
        || value["Certificate"]
            .as_str()
            .filter(|s| !s.is_empty())
            .is_none()
    {
        return Err(invalid("Invalid certificate store"));
    }
    let phones = value["Phones"]
        .as_array()
        .ok_or_else(|| invalid("Invalid trusted phones"))?;
    let mut ids = HashSet::new();
    for phone in phones {
        let id = phone["Id"].as_str().unwrap_or("");
        let secret = phone["Secret"].as_str().unwrap_or("");
        if !is_hex(id, 32)
            || !is_hex(secret, 64)
            || !ids.insert(id)
            || !phone["Name"].is_string()
            || !phone["Disabled"].is_array()
            || phone["Disabled"]
                .as_array()
                .unwrap()
                .iter()
                .any(|v| !v.is_string())
        {
            return Err(invalid("Invalid trusted phone"));
        }
    }
    Ok(())
}
pub struct IdentityStore {
    path: PathBuf,
    document: Value,
}
impl IdentityStore {
    pub fn open(root: &Path) -> io::Result<Self> {
        let path = root.join("identity.dat");
        let bytes = fs::read(&path)?;
        let plaintext = protect(&bytes, false)?;
        let document: Value = serde_json::from_slice(&plaintext)?;
        validate(&document)?;
        Ok(Self { path, document })
    }
    pub fn document(&self) -> &Value {
        &self.document
    }
    pub fn save(&mut self, document: Value) -> io::Result<()> {
        validate(&document)?;
        let plaintext = serde_json::to_vec(&document)?;
        let encrypted = protect(&plaintext, true)?;
        let tmp = self.path.with_file_name(format!(
            "identity.{}.{}.tmp",
            std::process::id(),
            NEXT_FILE.fetch_add(1, Ordering::Relaxed)
        ));
        let result = (|| {
            let mut file = OpenOptions::new().write(true).create_new(true).open(&tmp)?;
            file.write_all(&encrypted)?;
            file.sync_all()?;
            drop(file);
            if unsafe {
                MoveFileExW(
                    wide(&tmp).as_ptr(),
                    wide(&self.path).as_ptr(),
                    MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH,
                )
            } == 0
            {
                return Err(io::Error::last_os_error());
            }
            Ok(())
        })();
        if result.is_err() {
            let _ = fs::remove_file(&tmp);
        }
        result?;
        self.document = document;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn dpapi_round_trip_and_tamper_rejection() {
        let data = b"identity private fixture";
        let ciphertext = protect(data, true).unwrap();
        assert!(!ciphertext.windows(data.len()).any(|s| s == data));
        assert_eq!(protect(&ciphertext, false).unwrap(), data);
        let mut damaged = ciphertext;
        let i = damaged.len() / 2;
        damaged[i] ^= 0xff;
        assert!(protect(&damaged, false).is_err());
    }
    #[test]
    fn invalid_saved_phones_rejected() {
        let mut v = json!({"Certificate":"fixture","Phones":[{"Id":"0123456789abcdef0123456789abcdef","Secret":"01".repeat(32),"Name":"Phone","Disabled":[]}]});
        assert!(validate(&v).is_ok());
        v["Phones"][0]["Secret"] = json!("not a credential");
        assert!(validate(&v).is_err());
    }
    #[test]
    fn missing_identity_is_not_replaced() {
        let root = std::env::temp_dir().join(format!(
            "unity-identity-test-{}-{}",
            std::process::id(),
            NEXT_FILE.fetch_add(1, Ordering::Relaxed)
        ));
        fs::create_dir(&root).unwrap();
        assert!(IdentityStore::open(&root).is_err());
        assert!(!root.join("identity.dat").exists());
        fs::remove_dir(root).unwrap();
    }
    #[test]
    #[ignore = "requires an isolated identity created by the existing Windows host"]
    fn reads_and_rewrites_existing_managed_identity() {
        let source =
            std::env::var_os("UNITY_TEST_IDENTITY_ROOT").expect("UNITY_TEST_IDENTITY_ROOT");
        let root = std::env::temp_dir().join(format!(
            "unity-identity-interop-{}-{}",
            std::process::id(),
            NEXT_FILE.fetch_add(1, Ordering::Relaxed)
        ));
        fs::create_dir(&root).unwrap();
        fs::copy(
            PathBuf::from(source).join("identity.dat"),
            root.join("identity.dat"),
        )
        .unwrap();
        let mut store = IdentityStore::open(&root).unwrap();
        let original = store.document().clone();
        assert!(original["Certificate"].as_str().unwrap().len() > 100);
        store.save(original.clone()).unwrap();
        assert_eq!(IdentityStore::open(&root).unwrap().document(), &original);
        fs::remove_file(root.join("identity.dat")).unwrap();
        fs::remove_dir(root).unwrap();
    }
}
