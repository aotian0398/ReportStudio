#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use std::collections::hash_map::RandomState;
use std::collections::HashMap;
use std::hash::{BuildHasher, Hasher};
use std::io::{BufRead, BufReader, Read, Write};
use std::net::TcpListener;
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{self, Receiver};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};
use tauri::{AppHandle, Manager, RunEvent, State};
use tauri_plugin_opener::OpenerExt;
use url::Url;

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct BackendInfo {
    base_url: String,
    token: String,
    workspace: String,
    port: u16,
}

/// Persisted launcher mode: local workspace (sidecar) or enterprise server (browser login).
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct AppModeConfig {
    #[serde(default = "default_mode")]
    mode: String,
    #[serde(default)]
    server_url: String,
}

fn default_mode() -> String {
    "local".to_string()
}

impl Default for AppModeConfig {
    fn default() -> Self {
        AppModeConfig {
            mode: default_mode(),
            server_url: String::new(),
        }
    }
}

#[derive(Default)]
struct BackendState {
    info: Mutex<Option<BackendInfo>>,
    error: Mutex<Option<String>>,
    child: Mutex<Option<Child>>,
    mode: Mutex<Option<AppModeConfig>>,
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

// ------------------------------------------------------------------ launcher mode

fn mode_config_path(app: &AppHandle) -> Result<PathBuf, String> {
    app.path()
        .app_config_dir()
        .map(|dir| dir.join("mode.json"))
        .map_err(|err| format!("无法定位应用配置目录：{err}"))
}

fn load_mode_config(app: &AppHandle) -> AppModeConfig {
    let Ok(path) = mode_config_path(app) else {
        return AppModeConfig::default();
    };
    let Ok(text) = std::fs::read_to_string(&path) else {
        return AppModeConfig::default();
    };
    let config: AppModeConfig = serde_json::from_str(&text).unwrap_or_default();
    if config.mode != "enterprise" {
        return AppModeConfig::default();
    }
    match normalize_server_url(&config.server_url) {
        Ok(url) => AppModeConfig {
            mode: "enterprise".to_string(),
            server_url: url,
        },
        Err(_) => AppModeConfig::default(),
    }
}

fn save_mode_config(app: &AppHandle, config: &AppModeConfig) -> Result<(), String> {
    let path = mode_config_path(app)?;
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).map_err(|err| format!("无法创建配置目录：{err}"))?;
    }
    let json = serde_json::to_string_pretty(config).map_err(|err| format!("无法序列化模式配置：{err}"))?;
    std::fs::write(&path, json).map_err(|err| format!("无法保存模式配置：{err}"))
}

/// Validates an enterprise server base URL: https is required (http only for loopback dev),
/// credentials / query / fragment are rejected.
fn normalize_server_url(value: &str) -> Result<String, String> {
    let raw = value.trim().trim_end_matches('/');
    if raw.is_empty() {
        return Err("请填写企业服务器地址。".to_string());
    }
    let parsed = Url::parse(raw).map_err(|_| "企业服务器地址不是合法的 URL。".to_string())?;
    if parsed.scheme() != "https" && parsed.scheme() != "http" {
        return Err("企业服务器地址必须以 https:// 或 http:// 开头。".to_string());
    }
    if !parsed.username().is_empty() || parsed.password().is_some() {
        return Err("企业服务器地址不能包含用户名或密码。".to_string());
    }
    let host = parsed.host_str().ok_or_else(|| "企业服务器地址缺少主机名。".to_string())?;
    if parsed.scheme() == "http" && !matches!(host, "localhost" | "127.0.0.1" | "::1" | "[::1]") {
        return Err("企业服务器必须使用 https://（仅本机调试允许 http://localhost 或 http://127.0.0.1）。".to_string());
    }
    if parsed.query().is_some() || parsed.fragment().is_some() {
        return Err("企业服务器地址不能包含查询参数或锚点。".to_string());
    }
    Ok(raw.to_string())
}

#[tauri::command]
fn get_app_mode(app: AppHandle, state: State<BackendState>) -> AppModeConfig {
    if let Some(config) = state.mode.lock().unwrap().clone() {
        return config;
    }
    let config = load_mode_config(&app);
    *state.mode.lock().unwrap() = Some(config.clone());
    config
}

#[tauri::command]
fn set_app_mode(app: AppHandle, state: State<BackendState>, mode: String, server_url: Option<String>) -> Result<AppModeConfig, String> {
    let next = match mode.trim().to_ascii_lowercase().as_str() {
        "local" => AppModeConfig::default(),
        "enterprise" => AppModeConfig {
            mode: "enterprise".to_string(),
            server_url: normalize_server_url(server_url.as_deref().unwrap_or(""))?,
        },
        _ => return Err("不支持的运行模式。".to_string()),
    };
    save_mode_config(&app, &next)?;
    *state.mode.lock().unwrap() = Some(next.clone());
    if next.mode == "enterprise" {
        stop_backend(&state);
    } else {
        start_backend_if_stopped(&app, &state);
    }
    Ok(next)
}

// ------------------------------------------------------------------ Windows credential manager

const SECRET_SERVICE: &str = "ReportStudio.BiAgent.Desktop";

fn validate_secret_key(key: &str) -> Result<(), String> {
    if !key.starts_with("enterprise:") || key.len() > 400 || key.chars().any(|ch| ch.is_control()) {
        return Err("不支持的凭据键。".to_string());
    }
    Ok(())
}

/// Stores a token in Windows Credential Manager (never on disk in plain text).
#[tauri::command]
fn secret_set(key: String, value: String) -> Result<(), String> {
    validate_secret_key(&key)?;
    let entry = keyring::Entry::new(SECRET_SERVICE, &key).map_err(|err| format!("无法访问系统凭据库：{err}"))?;
    entry
        .set_password(&value)
        .map_err(|err| format!("保存凭据失败：{err}"))
}

#[tauri::command]
fn secret_get(key: String) -> Result<Option<String>, String> {
    validate_secret_key(&key)?;
    let entry = keyring::Entry::new(SECRET_SERVICE, &key).map_err(|err| format!("无法访问系统凭据库：{err}"))?;
    match entry.get_password() {
        Ok(value) => Ok(Some(value)),
        Err(keyring::Error::NoEntry) => Ok(None),
        Err(err) => Err(format!("读取凭据失败：{err}")),
    }
}

#[tauri::command]
fn secret_delete(key: String) -> Result<(), String> {
    validate_secret_key(&key)?;
    let entry = keyring::Entry::new(SECRET_SERVICE, &key).map_err(|err| format!("无法访问系统凭据库：{err}"))?;
    match entry.delete_credential() {
        Ok(()) => Ok(()),
        Err(keyring::Error::NoEntry) => Ok(()),
        Err(err) => Err(format!("删除凭据失败：{err}")),
    }
}

// ------------------------------------------------------------------ OAuth loopback callback (PKCE)

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct CallbackStart {
    id: String,
    redirect_uri: String,
}

#[derive(Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
struct CallbackResult {
    code: Option<String>,
    state: Option<String>,
    error: Option<String>,
    error_description: Option<String>,
}

#[derive(Default)]
struct OAuthState {
    next_id: AtomicU64,
    receivers: Mutex<HashMap<String, Receiver<Result<CallbackResult, String>>>>,
    cancel: Mutex<HashMap<String, Arc<AtomicBool>>>,
}

fn parse_callback_target(target: &str) -> CallbackResult {
    let mut result = CallbackResult::default();
    let Ok(url) = Url::parse(&format!("http://127.0.0.1{target}")) else {
        result.error = Some("invalid_request".to_string());
        result.error_description = Some("登录回调地址无效。".to_string());
        return result;
    };
    for (key, value) in url.query_pairs() {
        match key.as_ref() {
            "code" => result.code = Some(value.into_owned()),
            "state" => result.state = Some(value.into_owned()),
            "error" => result.error = Some(value.into_owned()),
            "error_description" => result.error_description = Some(value.into_owned()),
            _ => {}
        }
    }
    if result.code.is_none() && result.error.is_none() {
        result.error = Some("invalid_request".to_string());
        result.error_description = Some("登录回调缺少授权码。".to_string());
    }
    result
}

fn write_http_response(stream: &mut std::net::TcpStream, status: u16, reason: &str, content_type: &str, body: &str) {
    let response = format!(
        "HTTP/1.1 {status} {reason}\r\nContent-Type: {content_type}\r\nContent-Length: {}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n{body}",
        body.len()
    );
    let _ = stream.write_all(response.as_bytes());
    let _ = stream.flush();
}

fn callback_page(success: bool, message: Option<&str>) -> String {
    let title = if success { "登录成功" } else { "登录失败" };
    let detail = if success {
        "已完成授权，请关闭此页面并返回 ReportStudio BI Agent。".to_string()
    } else {
        format!("授权未完成：{}", message.unwrap_or("未知错误"))
    };
    let escaped = detail
        .replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('"', "&quot;");
    format!(
        "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>{title}</title><style>body{{font-family:system-ui,'Segoe UI',sans-serif;background:#f1f5f9;color:#0f172a;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0}}main{{background:#fff;border:1px solid #e2e8f0;border-radius:16px;padding:32px 36px;max-width:440px;text-align:center}}h1{{font-size:20px;margin:0 0 10px}}p{{color:#475569;line-height:1.7;margin:0}}</style></head><body><main><h1>{title}</h1><p>{escaped}</p></main></body></html>"
    )
}

#[tauri::command]
fn oauth_callback_start(state: State<OAuthState>) -> Result<CallbackStart, String> {
    let listener = TcpListener::bind(("127.0.0.1", 0)).map_err(|err| format!("无法启动登录回调监听：{err}"))?;
    let port = listener
        .local_addr()
        .map_err(|err| format!("无法读取登录回调端口：{err}"))?
        .port();
    let id = format!("oauth_{}", state.next_id.fetch_add(1, Ordering::SeqCst) + 1);
    let (sender, receiver) = mpsc::channel();
    let cancelled = Arc::new(AtomicBool::new(false));
    state.receivers.lock().unwrap().insert(id.clone(), receiver);
    state.cancel.lock().unwrap().insert(id.clone(), cancelled.clone());

    std::thread::spawn(move || {
        let _ = listener.set_nonblocking(true);
        let deadline = Instant::now() + Duration::from_secs(300);
        let mut completed = false;
        while Instant::now() < deadline && !cancelled.load(Ordering::SeqCst) {
            match listener.accept() {
                Ok((mut stream, _)) => {
                    let _ = stream.set_read_timeout(Some(Duration::from_secs(2)));
                    let mut buffer = [0u8; 8192];
                    let read = stream.read(&mut buffer).unwrap_or(0);
                    if read == 0 {
                        continue;
                    }
                    let request = String::from_utf8_lossy(&buffer[..read]);
                    let first_line = request.lines().next().unwrap_or("");
                    let mut parts = first_line.split_whitespace();
                    let method = parts.next().unwrap_or("");
                    let target = parts.next().unwrap_or("");
                    if method != "GET" || !target.starts_with("/callback") {
                        write_http_response(&mut stream, 404, "Not Found", "text/plain; charset=utf-8", "Not Found");
                        continue;
                    }
                    let result = parse_callback_target(target);
                    let failed = result.error.is_some();
                    let message = result
                        .error_description
                        .clone()
                        .or_else(|| result.error.clone());
                    let page = callback_page(!failed, message.as_deref());
                    write_http_response(&mut stream, 200, "OK", "text/html; charset=utf-8", &page);
                    let _ = sender.send(Ok(result));
                    completed = true;
                    break;
                }
                Err(err) if err.kind() == std::io::ErrorKind::WouldBlock => {
                    std::thread::sleep(Duration::from_millis(40));
                }
                Err(_) => break,
            }
        }
        if !completed {
            let message = if cancelled.load(Ordering::SeqCst) {
                "登录已取消。"
            } else {
                "登录超时：未在浏览器中完成授权。"
            };
            let _ = sender.send(Err(message.to_string()));
        }
    });

    Ok(CallbackStart {
        id,
        redirect_uri: format!("http://127.0.0.1:{port}/callback"),
    })
}

/// Waits for the browser redirect received by the loopback listener started in `oauth_callback_start`.
#[tauri::command]
fn oauth_callback_wait(id: String, timeout_ms: Option<u64>, state: State<OAuthState>) -> Result<CallbackResult, String> {
    let receiver = state
        .receivers
        .lock()
        .unwrap()
        .remove(&id)
        .ok_or_else(|| "登录会话不存在或已结束。".to_string())?;
    let timeout = Duration::from_millis(timeout_ms.unwrap_or(180_000).clamp(1_000, 300_000));
    match receiver.recv_timeout(timeout) {
        Ok(result) => {
            state.cancel.lock().unwrap().remove(&id);
            result
        }
        Err(mpsc::RecvTimeoutError::Timeout) => {
            if let Some(flag) = state.cancel.lock().unwrap().remove(&id) {
                flag.store(true, Ordering::SeqCst);
            }
            Err("登录超时：未在浏览器中完成授权。".to_string())
        }
        Err(mpsc::RecvTimeoutError::Disconnected) => {
            state.cancel.lock().unwrap().remove(&id);
            Err("登录回调监听已中断。".to_string())
        }
    }
}

#[tauri::command]
fn oauth_callback_cancel(id: String, state: State<OAuthState>) {
    if let Some(flag) = state.cancel.lock().unwrap().get(&id) {
        flag.store(true, Ordering::SeqCst);
    }
    state.receivers.lock().unwrap().remove(&id);
}

/// Opens the enterprise authorization URL in the system browser (not inside the webview).
#[tauri::command]
fn oauth_open_browser(app: AppHandle, url: String) -> Result<(), String> {
    let parsed = Url::parse(url.trim()).map_err(|_| "授权地址无效。".to_string())?;
    if parsed.scheme() != "https" && parsed.scheme() != "http" {
        return Err("授权地址必须以 http:// 或 https:// 开头。".to_string());
    }
    if parsed.host_str().is_none() {
        return Err("授权地址缺少主机名。".to_string());
    }
    app.opener()
        .open_url(parsed.to_string(), None::<&str>)
        .map_err(|err| format!("无法打开系统浏览器：{err}"))
}

// ------------------------------------------------------------------ enterprise knowledge upload helpers

const KNOWLEDGE_EXTENSIONS: &[&str] = &["md", "markdown", "txt", "csv", "html", "htm", "docx", "xlsx", "xlsm", "pptx"];
const MAX_UPLOAD_FILE_BYTES: u64 = 64 * 1024 * 1024;
const MAX_UPLOAD_FILES: usize = 200;

fn is_knowledge_file(path: &Path) -> bool {
    path.extension()
        .and_then(|ext| ext.to_str())
        .map(|ext| KNOWLEDGE_EXTENSIONS.contains(&ext.to_ascii_lowercase().as_str()))
        .unwrap_or(false)
}

fn collect_dir_files(dir: &Path, files: &mut Vec<PathBuf>, depth: usize) -> Result<(), String> {
    if depth > 8 {
        return Ok(());
    }
    let entries = std::fs::read_dir(dir).map_err(|err| format!("读取文件夹失败：{err}"))?;
    let mut paths: Vec<PathBuf> = entries.flatten().map(|entry| entry.path()).collect();
    paths.sort();
    for path in paths {
        let name = path.file_name().and_then(|item| item.to_str()).unwrap_or("");
        if name.starts_with('.') || name == "node_modules" {
            continue;
        }
        if path.is_dir() {
            collect_dir_files(&path, files, depth + 1)?;
        } else if is_knowledge_file(&path) {
            files.push(path);
            if files.len() > MAX_UPLOAD_FILES {
                return Ok(());
            }
        }
    }
    Ok(())
}

/// Expands a file or folder picked in the desktop dialog into supported knowledge files (max 200).
#[tauri::command]
fn collect_knowledge_paths(path: String) -> Result<Vec<String>, String> {
    let root = PathBuf::from(path.trim());
    if !root.exists() {
        return Err("选择的路径不存在。".to_string());
    }
    let mut files = Vec::new();
    if root.is_file() {
        if is_knowledge_file(&root) {
            files.push(root);
        }
    } else if root.is_dir() {
        collect_dir_files(&root, &mut files, 0)?;
    }
    if files.len() > MAX_UPLOAD_FILES {
        return Err(format!("一次最多上传 {MAX_UPLOAD_FILES} 个知识库文件，请分批添加。"));
    }
    Ok(files.into_iter().map(|item| item.to_string_lossy().to_string()).collect())
}

/// Reads a knowledge file selected by the user so the webview can upload it as multipart/form-data.
#[tauri::command]
fn read_knowledge_file(path: String) -> Result<tauri::ipc::Response, String> {
    let file = PathBuf::from(path.trim());
    if !file.is_file() || !is_knowledge_file(&file) {
        return Err("不支持的知识库文件类型。".to_string());
    }
    let meta = std::fs::metadata(&file).map_err(|err| format!("无法读取文件信息：{err}"))?;
    if meta.len() > MAX_UPLOAD_FILE_BYTES {
        return Err(format!("文件超过 64MB 上限：{}", file.file_name().and_then(|name| name.to_str()).unwrap_or("文件")));
    }
    let bytes = std::fs::read(&file).map_err(|err| format!("读取文件失败：{err}"))?;
    Ok(tauri::ipc::Response::new(bytes))
}

// ------------------------------------------------------------------ enterprise report temp files

const REPORT_EXTENSIONS: &[&str] = &["html", "htm", "docx", "pdf", "pptx"];
const MAX_REPORT_BYTES: usize = 256 * 1024 * 1024;

/// Saves a report downloaded by the enterprise-mode webview into a temporary directory and opens
/// it with the system default application (server-side paths do not exist on this machine).
#[tauri::command]
fn open_report_temp_file(app: AppHandle, name: String, base64: String) -> Result<String, String> {
    let safe_name = Path::new(&name)
        .file_name()
        .and_then(|item| item.to_str())
        .unwrap_or("")
        .trim()
        .to_string();
    if safe_name.is_empty() || safe_name.starts_with('.') {
        return Err("报告文件名不合法。".to_string());
    }
    let extension = Path::new(&safe_name)
        .extension()
        .and_then(|item| item.to_str())
        .map(|item| item.to_ascii_lowercase())
        .unwrap_or_default();
    if !REPORT_EXTENSIONS.contains(&extension.as_str()) {
        return Err("不支持打开该类型的报告文件。".to_string());
    }
    use base64::Engine as _;
    let bytes = base64::engine::general_purpose::STANDARD
        .decode(base64.as_bytes())
        .map_err(|_| "报告内容编码无效。".to_string())?;
    if bytes.is_empty() {
        return Err("报告内容为空。".to_string());
    }
    if bytes.len() > MAX_REPORT_BYTES {
        return Err("报告文件超过 256MB 上限。".to_string());
    }
    let dir = std::env::temp_dir().join("ReportStudioBiAgent").join("reports");
    std::fs::create_dir_all(&dir).map_err(|err| format!("无法创建临时目录：{err}"))?;
    // Best-effort cleanup of files older than 24 hours.
    if let Ok(entries) = std::fs::read_dir(&dir) {
        for entry in entries.flatten() {
            let stale = entry
                .metadata()
                .ok()
                .and_then(|meta| meta.modified().ok())
                .and_then(|modified| modified.elapsed().ok())
                .map(|age| age.as_secs() > 86_400)
                .unwrap_or(false);
            if stale {
                let _ = std::fs::remove_file(entry.path());
            }
        }
    }
    let stamp = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_millis())
        .unwrap_or(0);
    let target = dir.join(format!("{stamp}-{safe_name}"));
    std::fs::write(&target, &bytes).map_err(|err| format!("无法写入临时文件：{err}"))?;
    let target_text = target.to_string_lossy().to_string();
    app.opener()
        .open_path(target_text.clone(), None::<&str>)
        .map_err(|err| format!("无法用系统应用打开报告：{err}"))?;
    Ok(target_text)
}

// ------------------------------------------------------------------ local sidecar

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

const WORKSPACE_CONFIG_FILE: &str = "workspace.json";

#[derive(Clone, Serialize, Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct WorkspaceConfig {
    #[serde(default)]
    workspace: String,
}

/// Effective workspace plus the pieces the settings page needs to explain where it came from.
#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct WorkspaceInfo {
    path: String,
    default_path: String,
    configured_path: String,
    env_override: String,
}

fn workspace_config_path(app: &AppHandle) -> Result<PathBuf, String> {
    app.path()
        .app_config_dir()
        .map(|dir| dir.join(WORKSPACE_CONFIG_FILE))
        .map_err(|err| format!("无法定位应用配置目录：{err}"))
}

fn env_workspace() -> String {
    std::env::var("BIAGENT_WORKSPACE")
        .map(|value| value.trim().to_string())
        .unwrap_or_default()
}

fn load_workspace_config(app: &AppHandle) -> WorkspaceConfig {
    let Ok(path) = workspace_config_path(app) else {
        return WorkspaceConfig::default();
    };
    let Ok(text) = std::fs::read_to_string(&path) else {
        return WorkspaceConfig::default();
    };
    let mut config: WorkspaceConfig = serde_json::from_str(&text).unwrap_or_default();
    config.workspace = config.workspace.trim().to_string();
    config
}

fn save_workspace_config(app: &AppHandle, workspace: &str) -> Result<(), String> {
    let path = workspace_config_path(app)?;
    let target = workspace.trim();
    if target.is_empty() {
        return match std::fs::remove_file(&path) {
            Ok(()) => Ok(()),
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => Ok(()),
            Err(err) => Err(format!("无法重置工作区配置：{err}")),
        };
    }
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).map_err(|err| format!("无法创建配置目录：{err}"))?;
    }
    let config = WorkspaceConfig {
        workspace: target.to_string(),
    };
    let json = serde_json::to_string_pretty(&config).map_err(|err| format!("无法序列化工作区配置：{err}"))?;
    std::fs::write(&path, json).map_err(|err| format!("无法保存工作区配置：{err}"))
}

fn default_workspace_path(app: &AppHandle) -> PathBuf {
    let base = app
        .path()
        .document_dir()
        .or_else(|_| app.path().app_data_dir())
        .unwrap_or_else(|_| std::env::temp_dir());
    base.join("ReportStudioBiAgent")
}

/// Workspace precedence: BIAGENT_WORKSPACE env override, then workspace.json, then the default
/// Documents\ReportStudioBiAgent directory.
fn resolve_workspace(app: &AppHandle) -> PathBuf {
    let env = env_workspace();
    if !env.is_empty() {
        return PathBuf::from(env);
    }
    let configured = load_workspace_config(app).workspace;
    if !configured.is_empty() {
        return PathBuf::from(configured);
    }
    default_workspace_path(app)
}

fn workspace_info(app: &AppHandle) -> WorkspaceInfo {
    WorkspaceInfo {
        path: resolve_workspace(app).to_string_lossy().to_string(),
        default_path: default_workspace_path(app).to_string_lossy().to_string(),
        configured_path: load_workspace_config(app).workspace,
        env_override: env_workspace(),
    }
}

fn validate_workspace_input(value: &str) -> Result<PathBuf, String> {
    let trimmed = value.trim().trim_matches('"').trim();
    if trimmed.is_empty() {
        return Err("请填写工作区目录。".to_string());
    }
    if trimmed.chars().any(|ch| ch.is_control()) {
        return Err("工作区目录包含非法字符。".to_string());
    }
    let path = PathBuf::from(trimmed);
    if !path.is_absolute() {
        return Err("工作区目录必须是绝对路径（例如 D:\\bi-workspace）。".to_string());
    }
    if path.parent().is_none() {
        return Err("不能选择磁盘根目录，请选择或新建一个子目录。".to_string());
    }
    let cleaned = trimmed.trim_end_matches(['\\', '/']);
    if cleaned.is_empty() {
        return Err("工作区目录不合法。".to_string());
    }
    Ok(PathBuf::from(cleaned))
}

fn prepare_workspace_dir(path: &Path) -> Result<(), String> {
    if path.exists() && !path.is_dir() {
        return Err(format!("路径不是文件夹：{}", path.display()));
    }
    std::fs::create_dir_all(path)
        .map_err(|err| format!("无法创建或访问工作区目录 {}：{err}", path.display()))?;
    let probe = path.join(format!(".reportstudio-write-probe-{}", random_token()));
    let result = std::fs::write(&probe, b"");
    let _ = std::fs::remove_file(&probe);
    result.map_err(|err| format!("工作区目录不可写 {}：{err}", path.display()))
}

#[tauri::command]
fn get_workspace_info(app: AppHandle) -> WorkspaceInfo {
    workspace_info(&app)
}

/// Persists the selected workspace directory (empty path resets to the default), validates that it
/// is a writable directory, then restarts the local sidecar with the new `--dir`. The webview
/// reloads after this command returns so it reconnects to the new backend instance.
#[tauri::command]
fn set_workspace_directory(app: AppHandle, state: State<BackendState>, path: String) -> Result<WorkspaceInfo, String> {
    let mode = state
        .mode
        .lock()
        .unwrap()
        .clone()
        .unwrap_or_else(|| load_mode_config(&app));
    if mode.mode == "enterprise" {
        return Err("企业模式下不读写本地工作区，请先切换回本地工作区。".to_string());
    }
    let env = env_workspace();
    if !env.is_empty() {
        return Err(format!(
            "当前工作区由环境变量 BIAGENT_WORKSPACE 指定（{env}），请先移除该环境变量再在界面中设置。"
        ));
    }
    if path.trim().is_empty() {
        save_workspace_config(&app, "")?;
    } else {
        let normalized = validate_workspace_input(&path)?;
        prepare_workspace_dir(&normalized)?;
        save_workspace_config(&app, &normalized.to_string_lossy())?;
    }
    stop_backend(&state);
    spawn_backend(&app, &state);
    Ok(workspace_info(&app))
}

fn stop_backend(state: &BackendState) {
    *state.info.lock().unwrap() = None;
    *state.error.lock().unwrap() = None;
    let child = state.child.lock().unwrap().take();
    if let Some(mut child) = child {
        let _ = child.kill();
        let _ = child.wait();
    }
}

fn start_backend_if_stopped(app: &tauri::AppHandle, state: &BackendState) {
    let running = state.info.lock().unwrap().is_some() || state.child.lock().unwrap().is_some();
    if running {
        return;
    }
    *state.error.lock().unwrap() = None;
    spawn_backend(app, state);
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
    if let Err(err) = std::fs::create_dir_all(&workspace) {
        *state.error.lock().unwrap() = Some(format!(
            "无法创建或访问工作区目录 {}：{err}。请到「设置 → 工作区」重新选择目录。",
            workspace.display()
        ));
        return;
    }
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
                        // Ignore stale handshakes if the mode already switched to enterprise.
                        let enterprise = state
                            .mode
                            .lock()
                            .unwrap()
                            .as_ref()
                            .map(|config| config.mode == "enterprise")
                            .unwrap_or(false);
                        if !enterprise {
                            *state.info.lock().unwrap() = Some(info);
                        }
                        ready = true;
                    }
                }
                break;
            }
            if !ready {
                let state = app_handle.state::<BackendState>();
                let enterprise = state
                    .mode
                    .lock()
                    .unwrap()
                    .as_ref()
                    .map(|config| config.mode == "enterprise")
                    .unwrap_or(false);
                if !enterprise {
                    let mut error = state.error.lock().unwrap();
                    if error.is_none() {
                        *error = Some("后端服务启动失败或提前退出。".to_string());
                    }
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
        .manage(OAuthState::default())
        .invoke_handler(tauri::generate_handler![
            backend_status,
            get_app_mode,
            set_app_mode,
            get_workspace_info,
            set_workspace_directory,
            secret_set,
            secret_get,
            secret_delete,
            oauth_callback_start,
            oauth_callback_wait,
            oauth_callback_cancel,
            oauth_open_browser,
            collect_knowledge_paths,
            read_knowledge_file,
            open_report_temp_file
        ])
        .setup(|app| {
            let handle = app.handle().clone();
            let state = app.state::<BackendState>();
            let config = load_mode_config(&handle);
            let local = config.mode != "enterprise";
            *state.mode.lock().unwrap() = Some(config);
            if local {
                spawn_backend(&handle, state.inner());
            }
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error while building ReportStudio BI Agent")
        .run(|app_handle, event| {
            if let RunEvent::Exit = event {
                let state = app_handle.state::<BackendState>();
                stop_backend(&state);
            }
        });
}

#[cfg(test)]
mod workspace_tests {
    use super::*;

    #[test]
    fn validate_workspace_input_requires_an_absolute_non_root_directory() {
        assert!(validate_workspace_input("").is_err());
        assert!(validate_workspace_input("   ").is_err());
        assert!(validate_workspace_input("relative/path").is_err());
        assert!(validate_workspace_input("bad\npath").is_err());
        #[cfg(windows)]
        {
            assert!(validate_workspace_input("C:\\").is_err());
            assert_eq!(
                validate_workspace_input(" \"D:\\bi-workspace\\\" ").unwrap(),
                PathBuf::from("D:\\bi-workspace")
            );
        }
        #[cfg(not(windows))]
        {
            assert!(validate_workspace_input("/").is_err());
            assert_eq!(
                validate_workspace_input(" \"/tmp/bi-workspace/\" ").unwrap(),
                PathBuf::from("/tmp/bi-workspace")
            );
        }
    }

    #[test]
    fn prepare_workspace_dir_creates_directories_and_rejects_files() {
        let root = std::env::temp_dir().join(format!("rs-biagent-ws-test-{}", random_token()));
        let nested = root.join("nested").join("workspace");
        prepare_workspace_dir(&nested).unwrap();
        assert!(nested.is_dir());
        let file = root.join("not-a-dir");
        std::fs::write(&file, b"x").unwrap();
        let error = prepare_workspace_dir(&file).unwrap_err();
        assert!(error.contains("不是文件夹"));
        let _ = std::fs::remove_dir_all(&root);
    }
}
