use serde_json::{json, Value};
use std::os::windows::process::CommandExt;
use std::{
    io::{self, Read, Write},
    path::PathBuf,
    process::{Child, Command, Stdio},
    sync::mpsc::{self, Receiver, Sender},
    thread,
    time::Duration,
};

pub const MAX_FRAME: usize = 524_288;
pub fn write_frame(mut stream: impl Write, value: &Value) -> io::Result<()> {
    let bytes = serde_json::to_vec(value)?;
    if bytes.is_empty() || bytes.len() > MAX_FRAME {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "Request exceeds frame limit",
        ));
    }
    stream.write_all(&(bytes.len() as u32).to_be_bytes())?;
    stream.write_all(&bytes)?;
    stream.flush()
}
pub fn read_frame(mut stream: impl Read) -> io::Result<Value> {
    let mut header = [0u8; 4];
    stream.read_exact(&mut header)?;
    let size = u32::from_be_bytes(header) as usize;
    if size == 0 || size > MAX_FRAME {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "Invalid engine frame length",
        ));
    }
    let mut bytes = vec![0u8; size];
    stream.read_exact(&mut bytes)?;
    let value: Value = serde_json::from_slice(&bytes)?;
    if !value.is_object() {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "Expected engine object",
        ));
    }
    Ok(value)
}
pub struct Reply {
    pub request: Value,
    pub result: Result<Value, String>,
}
pub struct Engine {
    pub tx: Sender<Value>,
    pub rx: Receiver<Reply>,
}
struct OwnedChild(Child);
impl Drop for OwnedChild {
    fn drop(&mut self) {
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}
impl Engine {
    pub fn start(state: PathBuf, no_listen: bool) -> Self {
        let (tx, requests) = mpsc::channel::<Value>();
        let (responses, rx) = mpsc::channel();
        thread::spawn(move || {
            let task = || -> Result<(), String> {
                let exe = std::env::current_exe()
                    .map_err(|e| e.to_string())?
                    .with_file_name("Unity.NativeHost.exe");
                let mut command = Command::new(&exe);
                command.arg(&state);
                if no_listen {
                    command.arg("--no-listen");
                }
                let child = command
                    .creation_flags(0x08000000)
                    .stdin(Stdio::piped())
                    .stdout(Stdio::piped())
                    .stderr(Stdio::null())
                    .spawn()
                    .map_err(|e| format!("Could not start {}: {e}", exe.display()))?;
                let mut owned = OwnedChild(child);
                let mut input = owned.0.stdin.take().ok_or("Engine input missing")?;
                let mut output = owned.0.stdout.take().ok_or("Engine output missing")?;
                loop {
                    let request = match requests.recv_timeout(Duration::from_secs(2)) {
                        Ok(v) => v,
                        Err(mpsc::RecvTimeoutError::Timeout) => json!({"method":"snapshot"}),
                        Err(_) => break,
                    };
                    write_frame(&mut input, &request).map_err(|e| e.to_string())?;
                    let reply = read_frame(&mut output).map_err(|e| e.to_string())?;
                    let result = if reply["ok"].as_bool() == Some(true) {
                        Ok(reply["data"].clone())
                    } else {
                        Err(reply["error"]
                            .as_str()
                            .unwrap_or("Engine request failed")
                            .to_owned())
                    };
                    if responses.send(Reply { request, result }).is_err() {
                        break;
                    }
                }
                // Closing stdin lets the host dispose streams, restore displays,
                // and stop the listeners. Bound the wait if a driver is stuck.
                drop(input);
                for _ in 0..60 {
                    if owned.0.try_wait().map_err(|e| e.to_string())?.is_some() {
                        return Ok(());
                    }
                    thread::sleep(Duration::from_millis(100));
                }
                Ok(())
            };
            if let Err(e) = task() {
                let _ = responses.send(Reply {
                    request: json!({"method":"engine_error"}),
                    result: Err(e),
                });
            }
        });
        let _ = tx.send(json!({"method":"snapshot"}));
        Self { tx, rx }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn round_trip_unicode_and_big_endian() {
        let value = json!({"text":"Phone · தமிழ் 📱", "version":1});
        let mut bytes = Vec::new();
        write_frame(&mut bytes, &value).unwrap();
        assert_eq!(
            u32::from_be_bytes(bytes[..4].try_into().unwrap()) as usize,
            bytes.len() - 4
        );
        assert_eq!(read_frame(&bytes[..]).unwrap(), value);
    }
    #[test]
    fn rejects_invalid_and_truncated_frames() {
        for bytes in [
            &[0, 0, 0, 0][..],
            &[0, 8, 0, 1][..],
            &[0, 0, 0, 5, b'{'][..],
            &[0, 0, 0, 2, b'[', b']'][..],
            &[0, 0, 0, 2, 255, 255][..],
        ] {
            assert!(read_frame(bytes).is_err());
        }
    }
    #[test]
    fn refuses_oversize_request() {
        assert!(write_frame(Vec::new(), &json!({"x":"x".repeat(MAX_FRAME)})).is_err());
    }
}
