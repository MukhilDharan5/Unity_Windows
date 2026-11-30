use std::{env, path::PathBuf, process::Command};
fn main() {
    for path in [
        "app.rc",
        "app.manifest",
        "../src/Unity.Windows/Assets/Unity.ico",
    ] {
        println!("cargo:rerun-if-changed={path}");
    }
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let gnu = env::var("CARGO_CFG_TARGET_ENV").unwrap() == "gnu";
    let resource = out.join(if gnu { "unity-resource.o" } else { "unity.res" });
    let mut command = Command::new(if gnu { "windres" } else { "rc.exe" });
    if gnu {
        command.args(["-i", "app.rc", "-o"]).arg(&resource);
    } else {
        command
            .arg("/nologo")
            .arg(format!("/fo{}", resource.display()))
            .arg("app.rc");
    }
    assert!(
        command
            .status()
            .expect("Windows resource compiler is required")
            .success(),
        "resource compilation failed"
    );
    println!("cargo:rustc-link-arg={}", resource.display());
    if gnu {
        println!("cargo:rustc-link-arg=-static-libgcc");
    }
}
