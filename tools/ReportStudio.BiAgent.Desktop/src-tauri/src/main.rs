#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use std::collections::hash_map::RandomState;
use std::hash::{BuildHasher, Hasher};
use std::io::{BufRead, BufReader};
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::sync::Mutex;
use std::time::{SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};
use tauri::{Manager, RunEvent, State};

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct BackendInfo {
    base_url: String,
    token: String,
    workspace: String,
    port: u16,
}

#[derive(Default)]
struct BackendState {
    info: Mutex<Option<BackendInfo>>,
    error: Mutex<Option<String>>,
    child: Mutex<Option<Child>>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct BackendStatus {
    ready: bool,
    error: Option<String>,
    info: Option<BackendInfo>,
}

/// Polled by the webview until the sidecar prints its `BIAGENT_READY {json}` handshake line.
#[tauri::command]
fn backend_status(state: State<BackendState>) -> BackendStatus {
    let info = state.info.lock().unwrap().clone();
    let error = state.error.lock().unwrap().clone();
    BackendStatus {
        ready: info.is_some(),
        error,
        info,
    }
}

const SERVER_EXE: &str = "reportstudio-biagent.exe";

fn find_server_exe(app: &tauri::AppHandle) -> Option<PathBuf> {
    if let Ok(path) = std::env::var("BIAGENT_SERVER_EXE") {
        let candidate = PathBuf::from(path);
        if candidate.exists() {
            return Some(candidate);
        }
    }

    let mut roots: Vec<PathBuf> = Vec::new();
    if let Ok(resource_dir) = app.path().resource_dir() {
        roots.push(resource_dir);
    }
    if let Ok(exe_dir) = app.path().executable_dir() {
        roots.push(exe_dir);
    }
    for root in &roots {
        for candidate in [
            root.join("binaries/biagent-server").join(SERVER_EXE),
            root.join("biagent-server").join(SERVER_EXE),
            root.join(SERVER_EXE),
        ] {
            if candidate.exists() {
                return Some(candidate);
            }
        }
        if let Some(found) = find_in_tree(root, SERVER_EXE, 3) {
            return Some(found);
        }
    }

    // Development: run against the locally built backend next to this repository.
    let manifest_dir = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
    let dev_candidates = [
        manifest_dir.join("../../ReportStudio.BiAgent/bin/Release/net11.0").join(SERVER_EXE),
        manifest_dir.join("../../ReportStudio.BiAgent/bin/Debug/net11.0").join(SERVER_EXE),
        manifest_dir
            .join("../binaries/biagent-server")
            .join(SERVER_EXE),
    ];
    for candidate in dev_candidates {
        if candidate.exists() {
            return Some(candidate.canonicalize().unwrap_or(candidate));
        }
    }
    None
}

fn find_in_tree(dir: &PathBuf, file_name: &str, depth: usize) -> Option<PathBuf> {
    if depth == 0 {
        return None;
    }
    let entries = std::fs::read_dir(dir).ok()?;
    for entry in entries.flatten() {
        let path = entry.path();
        if path.is_dir() {
            if let Some(found) = find_in_tree(&path, file_name, depth - 1) {
                return Some(found);
            }
        } else if path.file_name().and_then(|name| name.to_str()) == Some(file_name) {
            return Some(path);
        }
    }
    None
}

fn random_token() -> String {
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_nanos())
        .unwrap_or(0);
    let mut hasher = RandomState::new().build_hasher();
    hasher.write_u128(nanos);
    hasher.write_u32(std::process::id());
    format!("{:016x}{:016x}", hasher.finish(), nanos as u64)
}

fn resolve_workspace(app: &tauri::AppHandle) -> PathBuf {
    if let Ok(path) = std::env::var("BIAGENT_WORKSPACE") {
        if !path.trim().is_empty() {
            return PathBuf::from(path);
        }
    }
    let base = app
        .path()
        .document_dir()
        .or_else(|_| app.path().app_data_dir())
        .unwrap_or_else(|_| std::env::temp_dir());
    base.join("ReportStudioBiAgent")
}

fn spawn_backend(app: &tauri::AppHandle, state: &BackendState) {
    let Some(exe) = find_server_exe(app) else {
        *state.error.lock().unwrap() = Some(
            "未找到后端程序 reportstudio-biagent.exe。请重新安装应用，或设置环境变量 BIAGENT_SERVER_EXE 指向后端程序。"
                .to_string(),
        );
        return;
    };
    let workspace = resolve_workspace(app);
    let _ = std::fs::create_dir_all(&workspace);
    let token = random_token();

    let mut command = Command::new(&exe);
    command
        .args([
            "serve",
            "--dir",
            &workspace.to_string_lossy(),
            "--port",
            "0",
            "--token",
            &token,
        ])
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null());
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        // CREATE_NO_WINDOW: do not flash a console window for the sidecar process.
        command.creation_flags(0x0800_0000);
    }

    let mut child = match command.spawn() {
        Ok(child) => child,
        Err(err) => {
            *state.error.lock().unwrap() = Some(format!("启动后端失败：{err}"));
            return;
        }
    };
    let stdout = child.stdout.take();
    *state.child.lock().unwrap() = Some(child);

    if let Some(stdout) = stdout {
        let app_handle = app.clone();
        let workspace_text = workspace.to_string_lossy().to_string();
        let token_clone = token.clone();
        std::thread::spawn(move || {
            let reader = BufReader::new(stdout);
            let mut ready = false;
            for line in reader.lines() {
                let Ok(line) = line else { break };
                let Some(payload) = line.strip_prefix("BIAGENT_READY ") else {
                    continue;
                };
                if let Ok(value) = serde_json::from_str::<serde_json::Value>(payload) {
                    let port = value
                        .get("port")
                        .and_then(|item| item.as_u64())
                        .unwrap_or(0) as u16;
                    if port > 0 {
                        let info = BackendInfo {
                            base_url: format!("http://127.0.0.1:{port}"),
                            token: token_clone.clone(),
                            workspace: value
                                .get("workspace")
                                .and_then(|item| item.as_str())
                                .map(String::from)
                                .unwrap_or(workspace_text),
                            port,
                        };
                        let state = app_handle.state::<BackendState>();
                        *state.info.lock().unwrap() = Some(info);
                        ready = true;
                    }
                }
                break;
            }
            if !ready {
                let state = app_handle.state::<BackendState>();
                let mut error = state.error.lock().unwrap();
                if error.is_none() {
                    *error = Some("后端服务启动失败或提前退出。".to_string());
                }
            }
        });
    }
}

fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_opener::init())
        .manage(BackendState::default())
        .invoke_handler(tauri::generate_handler![backend_status])
        .setup(|app| {
            let handle = app.handle().clone();
            let state = app.state::<BackendState>();
            spawn_backend(&handle, state.inner());
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error while building ReportStudio BI Agent")
        .run(|app_handle, event| {
            if let RunEvent::Exit = event {
                let state = app_handle.state::<BackendState>();
                let child = { state.child.lock().unwrap().take() };
                if let Some(mut child) = child {
                    let _ = child.kill();
                    let _ = child.wait();
                }
            }
        });
}
