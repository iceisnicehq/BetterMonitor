//! Read thread metadata from Codex's local state database.
//!
//! The database is opened read-only through the Windows inbox SQLite API. The
//! statement returns only screened metadata. A connection-local predicate
//! compares SQLite's borrowed text in place, without storing or returning
//! a copy of the first message.

use std::collections::HashMap;
use std::path::Path;

#[derive(Clone, Debug, Default)]
pub(super) struct ThreadMeta {
    pub title: Option<String>,
    pub model: Option<String>,
    pub effort: Option<String>,
}

pub(super) fn lookup(home: &Path, ids: &[String]) -> HashMap<String, ThreadMeta> {
    #[cfg(windows)]
    {
        windows::lookup(home, ids)
    }
    #[cfg(not(windows))]
    {
        let _ = (home, ids);
        HashMap::new()
    }
}

#[cfg(windows)]
mod windows {
    use super::ThreadMeta;
    use std::collections::HashMap;
    use std::ffi::{c_char, c_int, c_void, CString, OsStr};
    use std::os::windows::ffi::OsStrExt;
    use std::path::Path;
    use std::ptr;

    const SQLITE_OK: c_int = 0;
    const SQLITE_ROW: c_int = 100;
    const SQLITE_DONE: c_int = 101;
    const SQLITE_NULL: c_int = 5;
    const SQLITE_OPEN_READONLY: c_int = 0x0000_0001;
    const SQLITE_OPEN_PRIVATECACHE: c_int = 0x0004_0000;
    const LOAD_LIBRARY_SEARCH_SYSTEM32: u32 = 0x0000_0800;
    const SQLITE_TRANSIENT: isize = -1;
    const SQLITE_UTF8: c_int = 1;
    const SQLITE_DIRECTONLY: c_int = 0x80000;

    #[repr(C)]
    struct Sqlite3 {
        _private: [u8; 0],
    }
    #[repr(C)]
    struct Sqlite3Stmt {
        _private: [u8; 0],
    }

    type Scalar = unsafe extern "C" fn(*mut c_void, c_int, *mut *mut c_void);
    type CreateFunction = unsafe extern "C" fn(
        *mut Sqlite3,
        *const c_char,
        c_int,
        c_int,
        *mut c_void,
        Option<Scalar>,
        Option<Scalar>,
        Option<unsafe extern "C" fn(*mut c_void)>,
    ) -> c_int;
    type ValueText = unsafe extern "C" fn(*mut c_void) -> *const u8;
    type ValueBytes = unsafe extern "C" fn(*mut c_void) -> c_int;
    type ResultInt = unsafe extern "C" fn(*mut c_void, c_int);
    type Destructor = Option<unsafe extern "C" fn(*mut c_void)>;
    type OpenV2 =
        unsafe extern "C" fn(*const c_char, *mut *mut Sqlite3, c_int, *const c_char) -> c_int;
    type CloseV2 = unsafe extern "C" fn(*mut Sqlite3) -> c_int;
    type PrepareV2 = unsafe extern "C" fn(
        *mut Sqlite3,
        *const c_char,
        c_int,
        *mut *mut Sqlite3Stmt,
        *mut *const c_char,
    ) -> c_int;
    type BindText =
        unsafe extern "C" fn(*mut Sqlite3Stmt, c_int, *const c_char, c_int, Destructor) -> c_int;
    type Step = unsafe extern "C" fn(*mut Sqlite3Stmt) -> c_int;
    type ColumnText = unsafe extern "C" fn(*mut Sqlite3Stmt, c_int) -> *const u8;
    type ColumnType = unsafe extern "C" fn(*mut Sqlite3Stmt, c_int) -> c_int;
    type Reset = unsafe extern "C" fn(*mut Sqlite3Stmt) -> c_int;
    type ClearBindings = unsafe extern "C" fn(*mut Sqlite3Stmt) -> c_int;
    type Finalize = unsafe extern "C" fn(*mut Sqlite3Stmt) -> c_int;

    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn LoadLibraryExW(name: *const u16, file: *mut c_void, flags: u32) -> *mut c_void;
        fn GetProcAddress(module: *mut c_void, name: *const c_char) -> *mut c_void;
        fn FreeLibrary(module: *mut c_void) -> i32;
    }

    struct Api {
        module: *mut c_void,
        create_function: CreateFunction,
        value_text: ValueText,
        value_bytes: ValueBytes,
        result_int: ResultInt,
        open_v2: OpenV2,
        close_v2: CloseV2,
        prepare_v2: PrepareV2,
        bind_text: BindText,
        step: Step,
        column_text: ColumnText,
        column_type: ColumnType,
        reset: Reset,
        clear_bindings: ClearBindings,
        finalize: Finalize,
    }

    impl Api {
        unsafe fn load() -> Option<Self> {
            let name: Vec<u16> = OsStr::new("winsqlite3.dll")
                .encode_wide()
                .chain(Some(0))
                .collect();
            let module =
                LoadLibraryExW(name.as_ptr(), ptr::null_mut(), LOAD_LIBRARY_SEARCH_SYSTEM32);
            if module.is_null() {
                return None;
            }

            macro_rules! function {
                ($symbol:literal, $kind:ty) => {{
                    let symbol = concat!($symbol, "\0");
                    let address = GetProcAddress(module, symbol.as_ptr().cast());
                    if address.is_null() {
                        let _ = FreeLibrary(module);
                        return None;
                    }
                    std::mem::transmute::<*mut c_void, $kind>(address)
                }};
            }

            Some(Self {
                module,
                create_function: function!("sqlite3_create_function", CreateFunction),
                value_text: function!("sqlite3_value_text", ValueText),
                value_bytes: function!("sqlite3_value_bytes", ValueBytes),
                result_int: function!("sqlite3_result_int", ResultInt),
                open_v2: function!("sqlite3_open_v2", OpenV2),
                close_v2: function!("sqlite3_close_v2", CloseV2),
                prepare_v2: function!("sqlite3_prepare_v2", PrepareV2),
                bind_text: function!("sqlite3_bind_text", BindText),
                step: function!("sqlite3_step", Step),
                column_text: function!("sqlite3_column_text", ColumnText),
                column_type: function!("sqlite3_column_type", ColumnType),
                reset: function!("sqlite3_reset", Reset),
                clear_bindings: function!("sqlite3_clear_bindings", ClearBindings),
                finalize: function!("sqlite3_finalize", Finalize),
            })
        }
    }

    // SQLite calls a scalar on the same thread running sqlite3_step.
    // Keep that thread's function pointers valid until all its queries end.
    thread_local! {
        static API: Option<Api> = unsafe { Api::load() };
    }

    impl Drop for Api {
        fn drop(&mut self) {
            unsafe {
                let _ = FreeLibrary(self.module);
            }
        }
    }

    struct Db<'a> {
        api: &'a Api,
        raw: *mut Sqlite3,
    }

    impl Drop for Db<'_> {
        fn drop(&mut self) {
            unsafe {
                let _ = (self.api.close_v2)(self.raw);
            }
        }
    }

    struct Statement<'a> {
        api: &'a Api,
        raw: *mut Sqlite3Stmt,
    }

    impl Drop for Statement<'_> {
        fn drop(&mut self) {
            unsafe {
                let _ = (self.api.finalize)(self.raw);
            }
        }
    }

    pub(super) fn lookup(home: &Path, ids: &[String]) -> HashMap<String, ThreadMeta> {
        if ids.is_empty() {
            return HashMap::new();
        }
        let path = home.join("state_5.sqlite");
        let path = path.to_string_lossy();
        let Ok(path) = CString::new(path.as_bytes()) else {
            return HashMap::new();
        };

        API.with(|api| unsafe { lookup_opened(api.as_ref()?, &path, ids) })
            .unwrap_or_default()
    }

    unsafe fn lookup_opened(
        api: &Api,
        path: &CString,
        ids: &[String],
    ) -> Option<HashMap<String, ThreadMeta>> {
        let mut raw_db = ptr::null_mut();
        let result = (api.open_v2)(
            path.as_ptr(),
            &mut raw_db,
            SQLITE_OPEN_READONLY | SQLITE_OPEN_PRIVATECACHE,
            ptr::null(),
        );
        if result != SQLITE_OK || raw_db.is_null() {
            if !raw_db.is_null() {
                let _ = (api.close_v2)(raw_db);
            }
            return None;
        }
        let db = Db { api, raw: raw_db };

        // Old state databases may lack newer optional columns. Inspect only
        // table and column names, then select whichever metadata fields exist.
        let columns = table_columns(api, db.raw)?;
        if !columns.iter().any(|column| column == "id") {
            return None;
        }
        let has_name = columns.iter().any(|column| column == "name");
        let has_title = columns.iter().any(|column| column == "title");
        let has_message = columns.iter().any(|column| column == "first_user_message");
        let has_nickname = columns.iter().any(|column| column == "agent_nickname");
        let has_model = columns.iter().any(|column| column == "model");
        let has_effort = columns.iter().any(|column| column == "reasoning_effort");

        if has_message
            && (has_name || has_title)
            && (api.create_function)(
                db.raw,
                c"bm_distinct_title".as_ptr(),
                2,
                SQLITE_UTF8 | SQLITE_DIRECTONLY,
                ptr::null_mut(),
                Some(verify_title),
                None,
                None,
            ) != SQLITE_OK
        {
            return None;
        }
        let safe_name = safe_metadata_column("name", has_name, has_message);
        let safe_title = safe_metadata_column("title", has_title, has_message);
        let sql = format!(
            "SELECT id, {safe_name}, {safe_title}, {nickname}, {model}, {effort} FROM threads WHERE id=?1",
            nickname = if has_nickname { "agent_nickname" } else { "NULL" },
            model = if has_model { "model" } else { "NULL" },
            effort = if has_effort { "reasoning_effort" } else { "NULL" },
        );
        let sql = CString::new(sql).ok()?;
        let mut raw_stmt = ptr::null_mut();
        if (api.prepare_v2)(db.raw, sql.as_ptr(), -1, &mut raw_stmt, ptr::null_mut()) != SQLITE_OK
            || raw_stmt.is_null()
        {
            return None;
        }
        let statement = Statement { api, raw: raw_stmt };

        let mut found = HashMap::new();
        for id in ids {
            let Ok(id_c) = CString::new(id.as_bytes()) else {
                continue;
            };
            if (api.bind_text)(
                statement.raw,
                1,
                id_c.as_ptr(),
                -1,
                std::mem::transmute::<isize, Destructor>(SQLITE_TRANSIENT),
            ) != SQLITE_OK
            {
                let _ = (api.reset)(statement.raw);
                let _ = (api.clear_bindings)(statement.raw);
                continue;
            }

            if (api.step)(statement.raw) == SQLITE_ROW {
                let row_id = column_string(api, statement.raw, 0).unwrap_or_else(|| id.clone());
                let name = column_string(api, statement.raw, 1);
                let title = column_string(api, statement.raw, 2);
                let nickname = column_string(api, statement.raw, 3);
                let model = column_string(api, statement.raw, 4);
                let effort = column_string(api, statement.raw, 5);
                found.insert(
                    row_id,
                    ThreadMeta {
                        title: name.or(title).or(nickname),
                        model,
                        effort,
                    },
                );
            }
            let _ = (api.reset)(statement.raw);
            let _ = (api.clear_bindings)(statement.raw);
        }
        Some(found)
    }

    fn safe_metadata_column(column: &str, exists: bool, has_message: bool) -> String {
        // Without the comparison source, a name/title cannot be distinguished
        // from an automatically copied first prompt, so fail closed.
        if !exists || !has_message {
            return "NULL".to_owned();
        }
        format!("CASE WHEN bm_distinct_title({column},first_user_message) THEN {column} END")
    }

    // SQLite's built-in lower() only case-folds ASCII. Compare Unicode
    // characters lazily. NUL, empty text, either prefix and truncated title
    // prefixes all fail closed; an actual differing character allows a name.
    fn distinct_title(title: &str, first: &str) -> bool {
        fn folded(s: &str) -> impl Iterator<Item = char> + Clone + '_ {
            use unicode_normalization::UnicodeNormalization;
            s.nfkc()
                .filter(|ch| {
                    !ch.is_whitespace()
                        && !matches!(
                            ch,
                            '\u{feff}' | '\u{00ad}' | '\u{200b}'..='\u{200f}' | '\u{2060}'
                        )
                })
                .flat_map(char::to_uppercase)
        }
        if title.contains('\0') || first.contains('\0') {
            return false;
        }
        let mut a = folded(title);
        let mut b = folded(first);
        while let (Some(t), Some(p)) = (a.next(), b.next()) {
            if t == '…' || (t == '.' && a.clone().take(2).eq(['.', '.'])) {
                return false;
            }
            if t != p {
                return true;
            }
        }
        false
    }

    unsafe extern "C" fn verify_title(ctx: *mut c_void, count: c_int, args: *mut *mut c_void) {
        // A missing result is SQL NULL. Invalid UTF-8, unavailable text or
        // a failed comparison therefore cannot expose an unchecked title.
        let _ = std::panic::catch_unwind(|| {
            if count != 2 || args.is_null() {
                return;
            }
            API.with(|api| {
                let Some(api) = api.as_ref() else { return };
                let text = |value| {
                    let bytes = (api.value_text)(value);
                    if bytes.is_null() {
                        return None;
                    }
                    let n = usize::try_from((api.value_bytes)(value)).ok()?;
                    std::str::from_utf8(std::slice::from_raw_parts(bytes, n)).ok()
                };
                if let (Some(title), Some(first)) = (text(*args), text(*args.add(1))) {
                    (api.result_int)(ctx, c_int::from(distinct_title(title, first)));
                }
            });
        });
    }

    unsafe fn table_columns(api: &Api, db: *mut Sqlite3) -> Option<Vec<String>> {
        let sql = CString::new("PRAGMA table_info(threads)").ok()?;
        let mut raw_stmt = ptr::null_mut();
        if (api.prepare_v2)(db, sql.as_ptr(), -1, &mut raw_stmt, ptr::null_mut()) != SQLITE_OK
            || raw_stmt.is_null()
        {
            return None;
        }
        let statement = Statement { api, raw: raw_stmt };
        let mut columns = Vec::new();
        loop {
            match (api.step)(statement.raw) {
                SQLITE_ROW => {
                    if let Some(name) = column_string(api, statement.raw, 1) {
                        columns.push(name);
                    }
                }
                SQLITE_DONE => break,
                _ => return None,
            }
        }
        Some(columns)
    }

    unsafe fn column_string(
        api: &Api,
        statement: *mut Sqlite3Stmt,
        index: c_int,
    ) -> Option<String> {
        if (api.column_type)(statement, index) == SQLITE_NULL {
            return None;
        }
        let text = (api.column_text)(statement, index);
        if text.is_null() {
            return None;
        }
        let bytes = std::ffi::CStr::from_ptr(text.cast()).to_bytes();
        let value = String::from_utf8_lossy(bytes).trim().to_owned();
        (!value.is_empty()).then_some(value)
    }

    #[cfg(test)]
    mod tests {
        use super::{distinct_title, safe_metadata_column};

        #[test]
        fn unverified_names_are_never_selected_without_first_message() {
            assert_eq!(safe_metadata_column("name", true, false), "NULL");
            assert_eq!(safe_metadata_column("title", false, true), "NULL");
        }

        #[test]
        fn title_comparison_rejects_case_spacing_and_truncation_variants() {
            assert!(!distinct_title(
                "Приватная\u{a0}ЗАПИСЬ…",
                "приватная запись с подробностями"
            ));
            assert!(!distinct_title("one . . . end", "One more line"));
            assert!(!distinct_title("private\u{200b}text", "PRIVATE text"));
            assert!(!distinct_title("private text with suffix", "Private text"));
            assert!(!distinct_title("name\0suffix", "Different"));
            assert!(!distinct_title("name", "\u{202f}"));
            assert!(distinct_title("Обзор проекта", "другой текст"));
            assert!(distinct_title("New title", "Something else"));
            assert!(!distinct_title("Café", "Cafe\u{301} details"));
            assert!(!distinct_title("PRIVATE", "ＰＲＩＶＡＴＥ text"));
        }
    }
}
