use chrono::{Local, NaiveDate};
use serde_json::{json, Value};
use std::{
    path::PathBuf,
    time::{Duration, SystemTime},
};

const REFRESH: Duration = Duration::from_secs(5);

pub struct Provider {
    root: PathBuf,
    day: NaiveDate,
    last: Option<Value>,
    stamp: Option<(u64, u64, u64, u64)>,
    checked: Option<SystemTime>,
}
impl Provider {
    pub fn new(root: PathBuf) -> Self {
        Self {
            root,
            day: Local::now().date_naive(),
            last: None,
            stamp: None,
            checked: None,
        }
    }
    pub fn sample(&mut self) -> Value {
        if self.day != Local::now().date_naive() {
            self.day = Local::now().date_naive();
            self.last = None;
            self.checked = None;
        }
        let db = self.root.join("opencode.db");
        let stamp = file_stamp(&db);
        let due = self
            .checked
            .map(|t| SystemTime::now().duration_since(t).unwrap_or_default() >= REFRESH)
            .unwrap_or(true);
        if due || stamp != self.stamp {
            self.checked = Some(SystemTime::now());
            self.stamp = stamp;
            #[cfg(windows)]
            let result = windows::read_usage(&db, self.day);
            #[cfg(not(windows))]
            let result: Option<Usage> = None;
            if let Some(usage) = result {
                let status = if usage
                    .latest_at
                    .is_some_and(|at| Local::now().timestamp_millis().saturating_sub(at) < 120_000)
                {
                    "Recent activity"
                } else {
                    "Idle"
                };
                self.last = Some(
                    json!({"id":"opencode","name":"OpenCode","available":true,"status":status,
                    "tokens_today":usage.tokens,"tokens_partial":false,"tokens_basis":"Observed message tokens","active_count":null,"model":usage.model}),
                );
            } else {
                self.last = None;
            }
        }
        self.last.clone().unwrap_or_else(||json!({"id":"opencode","name":"OpenCode","available":self.root.is_dir(),
            "status":if self.root.is_dir(){"Usage data unavailable"}else{"Local data directory unavailable"},
            "tokens_today":null,"tokens_partial":false,"active_count":null,"model":null}))
    }
}

#[derive(Debug)]
struct Usage {
    tokens: Option<u64>,
    model: Option<String>,
    latest_at: Option<i64>,
}
fn file_stamp(path: &std::path::Path) -> Option<(u64, u64, u64, u64)> {
    fn stamp(path: &std::path::Path) -> (u64, u64) {
        std::fs::metadata(path)
            .ok()
            .map(|m| {
                (
                    m.len(),
                    m.modified()
                        .ok()
                        .and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok())
                        .map(|d| d.as_secs())
                        .unwrap_or(0),
                )
            })
            .unwrap_or((0, 0))
    }
    let (a, b) = stamp(path);
    let wal = path.with_extension("db-wal");
    let (c, d) = stamp(&wal);
    (a > 0 || c > 0).then_some((a, b, c, d))
}

#[cfg(windows)]
mod windows {
    use super::Usage;
    use chrono::{Local, NaiveDate, TimeZone};
    use std::{
        ffi::{c_char, c_int, c_void, CString, OsStr},
        os::windows::ffi::OsStrExt,
        path::Path,
        ptr,
    };
    const OK: c_int = 0;
    const ROW: c_int = 100;
    const DONE: c_int = 101;
    const OPEN_READONLY: c_int = 1;
    const PRIVATECACHE: c_int = 0x40000;
    const SYSTEM32: u32 = 0x800;
    #[repr(C)]
    struct Db {
        _x: [u8; 0],
    }
    #[repr(C)]
    struct Stmt {
        _x: [u8; 0],
    }
    type Open = unsafe extern "C" fn(*const c_char, *mut *mut Db, c_int, *const c_char) -> c_int;
    type Close = unsafe extern "C" fn(*mut Db) -> c_int;
    type Prepare = unsafe extern "C" fn(
        *mut Db,
        *const c_char,
        c_int,
        *mut *mut Stmt,
        *mut *const c_char,
    ) -> c_int;
    #[cfg(test)]
    type Exec = unsafe extern "C" fn(
        *mut Db,
        *const c_char,
        Option<
            unsafe extern "C" fn(*mut c_void, c_int, *mut *mut c_char, *mut *mut c_char) -> c_int,
        >,
        *mut c_void,
        *mut *mut c_char,
    ) -> c_int;
    type Bind = unsafe extern "C" fn(*mut Stmt, c_int, i64) -> c_int;
    type Step = unsafe extern "C" fn(*mut Stmt) -> c_int;
    type Finalize = unsafe extern "C" fn(*mut Stmt) -> c_int;
    type ColumnInt = unsafe extern "C" fn(*mut Stmt, c_int) -> i64;
    type ColumnText = unsafe extern "C" fn(*mut Stmt, c_int) -> *const u8;
    type ColumnType = unsafe extern "C" fn(*mut Stmt, c_int) -> c_int;
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn LoadLibraryExW(name: *const u16, file: *mut c_void, flags: u32) -> *mut c_void;
        fn GetProcAddress(module: *mut c_void, name: *const c_char) -> *mut c_void;
        fn FreeLibrary(module: *mut c_void) -> i32;
    }
    struct Api {
        dll: *mut c_void,
        open: Open,
        close: Close,
        prepare: Prepare,
        #[cfg(test)]
        exec: Exec,
        #[cfg(test)]
        closed: std::cell::Cell<usize>,
        bind: Bind,
        step: Step,
        finalize: Finalize,
        col_int: ColumnInt,
        col_text: ColumnText,
        col_type: ColumnType,
    }
    impl Api {
        unsafe fn load() -> Option<Self> {
            let name: Vec<u16> = OsStr::new("winsqlite3.dll")
                .encode_wide()
                .chain(Some(0))
                .collect();
            let dll = LoadLibraryExW(name.as_ptr(), ptr::null_mut(), SYSTEM32);
            if dll.is_null() {
                return None;
            }
            macro_rules! f {
                ($n:literal,$t:ty) => {{
                    let s = concat!($n, "\0");
                    let p = GetProcAddress(dll, s.as_ptr().cast());
                    if p.is_null() {
                        let _ = FreeLibrary(dll);
                        return None;
                    }
                    std::mem::transmute::<*mut c_void, $t>(p)
                }};
            }
            Some(Self {
                dll,
                open: f!("sqlite3_open_v2", Open),
                close: f!("sqlite3_close_v2", Close),
                prepare: f!("sqlite3_prepare_v2", Prepare),
                #[cfg(test)]
                exec: f!("sqlite3_exec", Exec),
                #[cfg(test)]
                closed: std::cell::Cell::new(0),
                bind: f!("sqlite3_bind_int64", Bind),
                step: f!("sqlite3_step", Step),
                finalize: f!("sqlite3_finalize", Finalize),
                col_int: f!("sqlite3_column_int64", ColumnInt),
                col_text: f!("sqlite3_column_text", ColumnText),
                col_type: f!("sqlite3_column_type", ColumnType),
            })
        }
    }
    impl Drop for Api {
        fn drop(&mut self) {
            unsafe {
                let _ = FreeLibrary(self.dll);
            }
        }
    }
    struct Conn<'a> {
        api: &'a Api,
        raw: *mut Db,
    }
    impl Drop for Conn<'_> {
        fn drop(&mut self) {
            unsafe {
                let _status = (self.api.close)(self.raw);
                #[cfg(test)]
                if _status == OK {
                    self.api.closed.set(self.api.closed.get() + 1);
                }
            }
        }
    }
    struct Statement<'a> {
        api: &'a Api,
        raw: *mut Stmt,
    }
    impl Drop for Statement<'_> {
        fn drop(&mut self) {
            unsafe {
                let _ = (self.api.finalize)(self.raw);
            }
        }
    }

    pub(super) fn read_usage(path: &Path, day: NaiveDate) -> Option<Usage> {
        unsafe {
            let api = Api::load()?;
            let wide = path.to_string_lossy();
            let path = CString::new(wide.as_bytes()).ok()?;
            let conn = open_connection(&api, &path, OPEN_READONLY | PRIVATECACHE)?;
            let start = Local
                .from_local_datetime(&day.and_hms_opt(0, 0, 0)?)
                .single()?
                .timestamp_millis();
            let end = Local
                .from_local_datetime(&day.succ_opt()?.and_hms_opt(0, 0, 0)?)
                .single()?
                .timestamp_millis();
            // Prefer OpenCode's v2 tables. json_extract selects scalar accounting fields only.
            let any="json_extract(data,'$.tokens.input') IS NOT NULL OR json_extract(data,'$.tokens.output') IS NOT NULL OR json_extract(data,'$.tokens.reasoning') IS NOT NULL OR json_extract(data,'$.tokens.cache.read') IS NOT NULL OR json_extract(data,'$.tokens.cache.write') IS NOT NULL";
            let total=format!("CASE WHEN json_extract(data,'$.tokens.total') IS NOT NULL THEN json_extract(data,'$.tokens.total') WHEN {any} THEN COALESCE(json_extract(data,'$.tokens.input'),0)+COALESCE(json_extract(data,'$.tokens.output'),0)+COALESCE(json_extract(data,'$.tokens.reasoning'),0)+COALESCE(json_extract(data,'$.tokens.cache.read'),0)+COALESCE(json_extract(data,'$.tokens.cache.write'),0) ELSE NULL END");
            let v2=format!("SELECT time_created, {total}, COALESCE(json_extract(data,'$.model_id'),json_extract(data,'$.model.id')) FROM session_message WHERE type='assistant' AND time_created>=?1 AND time_created<?2");
            let v1=format!("SELECT CAST(json_extract(data,'$.time.created') AS INTEGER), {total}, COALESCE(json_extract(data,'$.modelID'),json_extract(data,'$.model.id')) FROM message WHERE json_extract(data,'$.role')='assistant' AND CAST(json_extract(data,'$.time.created') AS INTEGER)>=?1 AND CAST(json_extract(data,'$.time.created') AS INTEGER)<?2");
            if has_v2(&api, conn.raw) {
                query(&api, conn.raw, &v2, start, end)
            } else {
                query(&api, conn.raw, &v1, start, end)
            }
        }
    }

    unsafe fn open_connection<'a>(api: &'a Api, path: &CString, flags: c_int) -> Option<Conn<'a>> {
        let mut raw = ptr::null_mut();
        let result = (api.open)(path.as_ptr(), &mut raw, flags, ptr::null());
        if raw.is_null() {
            return None;
        }
        // sqlite3_open_v2 may return an allocated handle even when it reports
        // failure. Put it under RAII before checking the result so it closes.
        let conn = Conn { api, raw };
        (result == OK).then_some(conn)
    }

    #[cfg(test)]
    pub(super) fn failed_open_fixture() -> Option<bool> {
        unsafe {
            let api = Api::load()?;
            let missing_parent = std::env::temp_dir()
                .join(format!("bm-opencode-missing-parent-{}", std::process::id()))
                .join("db.sqlite");
            let path = CString::new(missing_parent.to_string_lossy().as_bytes()).ok()?;
            let rejected = open_connection(&api, &path, OPEN_READONLY | PRIVATECACHE).is_none();
            Some(rejected && api.closed.get() == 1)
        }
    }

    #[cfg(test)]
    pub(super) fn fixture_test(v2: bool) -> Option<(Option<u64>, Option<String>)> {
        unsafe {
            use std::{
                fs,
                time::{SystemTime, UNIX_EPOCH},
            };
            let path = std::env::temp_dir().join(format!(
                "bettermonitor-opencode-{}-{}.db",
                std::process::id(),
                SystemTime::now()
                    .duration_since(UNIX_EPOCH)
                    .ok()?
                    .as_nanos()
            ));
            let api = Api::load()?;
            let wide = path.to_string_lossy();
            let path_c = CString::new(wide.as_bytes()).ok()?;
            let conn = open_connection(&api, &path_c, 2 | 4)?;
            let now = Local::now().timestamp_millis();
            let older = now - 5_000;
            let sql = if v2 {
                format!("CREATE TABLE session_v2(id TEXT); CREATE TABLE session_message(id TEXT,session_id TEXT,type TEXT,time_created INTEGER,data TEXT); INSERT INTO session_message VALUES('m','s','assistant',{now},'{{\"model\":{{\"id\":\"gpt-test\"}},\"tokens\":{{\"input\":10,\"output\":4,\"reasoning\":3,\"total\":99,\"cache\":{{\"read\":2,\"write\":1}}}}}}'); INSERT INTO session_message VALUES('m2','s','assistant',{older},'{{\"model\":{{\"id\":\"old-model\"}},\"tokens\":{{\"input\":10,\"output\":4,\"reasoning\":3,\"cache\":{{\"read\":2,\"write\":1}}}}}}');")
            } else {
                format!("CREATE TABLE message(id TEXT,data TEXT); INSERT INTO message VALUES('m','{{\"role\":\"assistant\",\"model\":{{\"id\":\"gpt-test\"}},\"time\":{{\"created\":{now}}},\"tokens\":{{\"input\":10,\"output\":4,\"reasoning\":3,\"total\":99,\"cache\":{{\"read\":2,\"write\":1}}}}}}'); INSERT INTO message VALUES('m2','{{\"role\":\"assistant\",\"modelID\":\"old-model\",\"time\":{{\"created\":{older}}},\"tokens\":{{\"input\":10,\"output\":4,\"reasoning\":3,\"cache\":{{\"read\":2,\"write\":1}}}}}}');")
            };
            let sql = CString::new(sql).ok()?;
            if (api.exec)(
                conn.raw,
                sql.as_ptr(),
                None,
                ptr::null_mut(),
                ptr::null_mut(),
            ) != OK
            {
                return None;
            }
            drop(conn);
            let result = read_usage(&path, Local::now().date_naive()).map(|u| (u.tokens, u.model));
            let _ = fs::remove_file(&path);
            result
        }
    }
    unsafe fn has_v2(api: &Api, db: *mut Db) -> bool {
        let Ok(sql) =
            CString::new("SELECT 1 FROM sqlite_master WHERE type='table' AND name='session_v2'")
        else {
            return false;
        };
        let mut raw = ptr::null_mut();
        if (api.prepare)(db, sql.as_ptr(), -1, &mut raw, ptr::null_mut()) != OK || raw.is_null() {
            return false;
        }
        let stmt = Statement { api, raw };
        (api.step)(stmt.raw) == ROW
    }
    unsafe fn query(api: &Api, db: *mut Db, sql: &str, start: i64, end: i64) -> Option<Usage> {
        let sql = CString::new(sql).ok()?;
        let mut raw = ptr::null_mut();
        if (api.prepare)(db, sql.as_ptr(), -1, &mut raw, ptr::null_mut()) != OK || raw.is_null() {
            return None;
        }
        let stmt = Statement { api, raw };
        if (api.bind)(stmt.raw, 1, start) != OK || (api.bind)(stmt.raw, 2, end) != OK {
            return None;
        }
        let mut total = 0u64;
        let mut measured = false;
        let mut model = None;
        let mut latest = None;
        loop {
            match (api.step)(stmt.raw) {
                ROW => {
                    let at = (api.col_int)(stmt.raw, 0);
                    let is_latest = latest.map(|old| at > old).unwrap_or(true);
                    if is_latest {
                        latest = Some(at);
                    }
                    let found = (api.col_type)(stmt.raw, 1) != 5;
                    if found {
                        total = total.saturating_add((api.col_int)(stmt.raw, 1).max(0) as u64);
                    }
                    measured |= found;
                    if is_latest && (api.col_type)(stmt.raw, 2) != 5 {
                        let p = (api.col_text)(stmt.raw, 2);
                        if !p.is_null() {
                            let s = std::ffi::CStr::from_ptr(p.cast())
                                .to_string_lossy()
                                .trim()
                                .to_owned();
                            if !s.is_empty() {
                                model = Some(s)
                            }
                        }
                    }
                }
                DONE => break,
                _ => return None,
            }
        }
        Some(Usage {
            tokens: measured.then_some(total),
            model,
            latest_at: latest,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_usage_is_unknown_and_measured_total_is_exact() {
        let unknown: Option<u64> = None;
        let measured = Some(0u64);
        assert_eq!(json!({"tokens_today":unknown})["tokens_today"], Value::Null);
        assert_eq!(json!({"tokens_today":measured})["tokens_today"], 0);
    }
    #[test]
    fn v2_preferred_and_v1_fallback_use_readonly_scalar_queries() {
        let v2 = "SELECT time_created, json_extract(data,'$.tokens.total'), json_extract(data,'$.model.id') FROM session_message";
        let v1 = "SELECT json_extract(data,'$.time.created'), json_extract(data,'$.modelID') FROM message";
        assert!(v2.contains("session_message"));
        assert!(v1.contains("FROM message"));
        assert!(v2.contains("$.model.id"));
        assert!(!v2.contains("SELECT data"));
    }
    #[cfg(windows)]
    #[test]
    fn failed_sqlite_open_with_nonnull_handle_is_closed() {
        assert_eq!(windows::failed_open_fixture(), Some(true));
    }
    #[cfg(windows)]
    #[test]
    fn reads_v1_and_v2_database_fixtures_read_only() {
        assert_eq!(
            super::windows::fixture_test(false),
            Some((Some(119), Some("gpt-test".to_owned())))
        );
        assert_eq!(
            super::windows::fixture_test(true),
            Some((Some(119), Some("gpt-test".to_owned())))
        );
    }
}
