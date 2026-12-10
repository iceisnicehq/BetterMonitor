//! Low-overhead Windows system counters.
//!
//! PDH English counters are used for disk and GPU utilization; CPU, memory,
//! and network statistics use native Windows APIs.

use serde_json::{json, Value};

#[derive(Default)]
pub struct SystemMonitor {
    #[cfg(windows)]
    state: windows::State,
}

impl SystemMonitor {
    pub fn new() -> Self {
        Self::default()
    }

    /// Sample system usage. Rates are bytes per second; unavailable counters
    /// are represented by JSON `null`.
    pub fn sample(&mut self) -> Value {
        #[cfg(windows)]
        {
            let (up_bps, down_bps) = self.state.network_rates();
            let cpu_pct = self.state.cpu_pct();
            let (ram_used, ram_total, ram_pct) = self.state.memory();
            let (disk_pct, gpu_pct) = self.state.sample_pdh();
            json!({
                "up_bps": up_bps,
                "down_bps": down_bps,
                "cpu_pct": cpu_pct,
                "ram_pct": ram_pct,
                "gpu_pct": gpu_pct,
                "disk_pct": disk_pct,
                "ram_used": ram_used,
                "ram_total": ram_total,
            })
        }
        #[cfg(not(windows))]
        {
            json!({
                "up_bps": null, "down_bps": null, "cpu_pct": null,
                "ram_pct": null, "gpu_pct": null, "disk_pct": null,
                "ram_used": null, "ram_total": null,
            })
        }
    }
}

#[cfg(windows)]
mod windows {
    use std::{
        collections::HashMap,
        mem::{size_of, zeroed},
        ptr::{null, null_mut},
        time::Instant,
    };
    use windows_sys::Win32::NetworkManagement::{
        IpHelper::{
            FreeMibTable, GetIfTable2, IF_TYPE_ETHERNET_CSMACD, IF_TYPE_IEEE80211, MIB_IF_ROW2,
            MIB_IF_TABLE2,
        },
        Ndis::IfOperStatusUp,
    };

    type Bool = i32;
    type Dword = u32;
    type Handle = *mut core::ffi::c_void;
    type PdhQuery = Handle;
    type PdhCounter = Handle;

    #[repr(C)]
    #[derive(Clone, Copy)]
    struct FileTime {
        low: Dword,
        high: Dword,
    }

    #[repr(C)]
    struct MemoryStatusEx {
        length: Dword,
        memory_load: Dword,
        total_phys: u64,
        avail_phys: u64,
        total_page_file: u64,
        avail_page_file: u64,
        total_virtual: u64,
        avail_virtual: u64,
        avail_extended_virtual: u64,
    }

    #[repr(C)]
    union PdhValueUnion {
        long_value: i32,
        double_value: f64,
        large_value: i64,
        ansi_string: *const i8,
        wide_string: *const u16,
    }
    #[repr(C)]
    struct PdhFmtValue {
        status: Dword,
        value: PdhValueUnion,
    }
    #[repr(C)]
    struct PdhFmtItemW {
        name: *const u16,
        value: PdhFmtValue,
    }

    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetSystemTimes(idle: *mut FileTime, kernel: *mut FileTime, user: *mut FileTime) -> Bool;
        fn GlobalMemoryStatusEx(status: *mut MemoryStatusEx) -> Bool;
    }
    #[link(name = "pdh")]
    unsafe extern "system" {
        fn PdhOpenQueryW(source: *const u16, user_data: usize, query: *mut PdhQuery) -> Dword;
        fn PdhAddEnglishCounterW(
            query: PdhQuery,
            path: *const u16,
            user_data: usize,
            counter: *mut PdhCounter,
        ) -> Dword;
        fn PdhCollectQueryData(query: PdhQuery) -> Dword;
        fn PdhGetFormattedCounterValue(
            counter: PdhCounter,
            format: Dword,
            counter_type: *mut Dword,
            value: *mut PdhFmtValue,
        ) -> Dword;
        fn PdhGetFormattedCounterArrayW(
            counter: PdhCounter,
            format: Dword,
            buffer_size: *mut Dword,
            item_count: *mut Dword,
            items: *mut PdhFmtItemW,
        ) -> Dword;
        fn PdhCloseQuery(query: PdhQuery) -> Dword;
    }

    const PDH_FMT_DOUBLE: Dword = 0x0000_0200;
    const PDH_MORE_DATA: Dword = 0x8000_07D2;

    #[derive(Default)]
    pub(super) struct State {
        cpu_previous: Option<(u64, u64)>,
        network_previous: Option<(HashMap<u64, (u64, u64)>, Instant)>,
        pdh: PdhState,
    }

    struct PdhState {
        query: PdhQuery,
        disk: PdhCounter,
        gpu: PdhCounter,
    }
    impl Default for PdhState {
        fn default() -> Self {
            Self {
                query: null_mut(),
                disk: null_mut(),
                gpu: null_mut(),
            }
        }
    }
    unsafe impl Send for PdhState {}

    impl Drop for PdhState {
        fn drop(&mut self) {
            if !self.query.is_null() {
                unsafe {
                    PdhCloseQuery(self.query);
                }
            }
        }
    }

    impl State {
        pub fn cpu_pct(&mut self) -> Option<f64> {
            let mut idle = FileTime { low: 0, high: 0 };
            let mut kernel = idle;
            let mut user = idle;
            if unsafe { GetSystemTimes(&mut idle, &mut kernel, &mut user) } == 0 {
                return None;
            }
            let idle = filetime(idle);
            let total = filetime(kernel).checked_add(filetime(user))?;
            let current = (total, idle);
            let result = self.cpu_previous.and_then(|previous| {
                let total_delta = total.checked_sub(previous.0)?;
                let idle_delta = idle.checked_sub(previous.1)?;
                percentage(total_delta.saturating_sub(idle_delta), total_delta)
            });
            self.cpu_previous = Some(current);
            result
        }

        pub fn memory(&self) -> (Option<u64>, Option<u64>, Option<f64>) {
            let mut status: MemoryStatusEx = unsafe { zeroed() };
            status.length = size_of::<MemoryStatusEx>() as Dword;
            if unsafe { GlobalMemoryStatusEx(&mut status) } == 0 {
                return (None, None, None);
            }
            let used = status.total_phys.saturating_sub(status.avail_phys);
            (
                Some(used),
                Some(status.total_phys),
                percentage(used, status.total_phys),
            )
        }

        pub fn network_rates(&mut self) -> (Option<f64>, Option<f64>) {
            let current = match network_octets() {
                Some(v) => v,
                None => return (None, None),
            };
            let now = Instant::now();
            let previous = self.network_previous.replace((current.clone(), now));
            let Some((old, old_time)) = previous else {
                return (None, None);
            };
            if current.is_empty() {
                return (None, None);
            }
            let seconds = now.duration_since(old_time).as_secs_f64();
            if seconds <= 0.0 {
                return (None, None);
            }
            let mut sent_delta = 0u64;
            let mut received_delta = 0u64;
            let mut comparable = 0;
            for (luid, (sent, received)) in current {
                if let Some((old_sent, old_received)) = old.get(&luid) {
                    if let (Some(tx), Some(rx)) = (
                        monotonic_delta(*old_sent, sent),
                        monotonic_delta(*old_received, received),
                    ) {
                        sent_delta = sent_delta.saturating_add(tx as u64);
                        received_delta = received_delta.saturating_add(rx as u64);
                        comparable += 1;
                    }
                }
            }
            let divisor = (comparable > 0).then_some(seconds);
            (
                divisor.map(|s| sent_delta as f64 / s),
                divisor.map(|s| received_delta as f64 / s),
            )
        }

        pub fn sample_pdh(&mut self) -> (Option<f64>, Option<f64>) {
            self.pdh.sample()
        }
    }

    fn filetime(value: FileTime) -> u64 {
        (u64::from(value.high) << 32) | u64::from(value.low)
    }
    fn percentage(numerator: u64, denominator: u64) -> Option<f64> {
        (denominator != 0)
            .then(|| (numerator as f64 * 100.0 / denominator as f64).clamp(0.0, 100.0))
    }
    fn monotonic_delta(old: u64, new: u64) -> Option<f64> {
        if new < old {
            None
        } else {
            Some((new - old) as f64)
        }
    }

    fn network_octets() -> Option<HashMap<u64, (u64, u64)>> {
        let mut table: *mut MIB_IF_TABLE2 = null_mut();
        if unsafe { GetIfTable2(&mut table) } != 0 || table.is_null() {
            return None;
        }
        let (rows, count) = unsafe { ((*table).Table.as_ptr(), (*table).NumEntries as usize) };
        let mut result = HashMap::new();
        for i in 0..count {
            let row: &MIB_IF_ROW2 = unsafe { &*rows.add(i) };
            // HardwareInterface excludes virtual bridges and tunnels that can
            // duplicate traffic already counted by a physical adapter.
            if row.OperStatus == IfOperStatusUp
                && (row.Type == IF_TYPE_ETHERNET_CSMACD || row.Type == IF_TYPE_IEEE80211)
                && (row.InterfaceAndOperStatusFlags._bitfield & 0x01) != 0
            {
                let luid = unsafe { row.InterfaceLuid.Value };
                result.insert(luid, (row.OutOctets, row.InOctets));
            }
        }
        unsafe {
            FreeMibTable(table.cast());
        }
        Some(result)
    }

    impl PdhState {
        fn ensure(&mut self) {
            if !self.query.is_null() {
                return;
            }
            let mut query = null_mut();
            if unsafe { PdhOpenQueryW(null(), 0, &mut query) } != 0 {
                return;
            }
            let disk_path = wide(r"\PhysicalDisk(_Total)\% Idle Time");
            let gpu_path = wide(r"\GPU Engine(*)\Utilization Percentage");
            let mut disk = null_mut();
            let mut gpu = null_mut();
            unsafe {
                let _ = PdhAddEnglishCounterW(query, disk_path.as_ptr(), 0, &mut disk);
                let _ = PdhAddEnglishCounterW(query, gpu_path.as_ptr(), 0, &mut gpu);
                let _ = PdhCollectQueryData(query);
            }
            self.query = query;
            self.disk = disk;
            self.gpu = gpu;
        }

        pub fn sample(&mut self) -> (Option<f64>, Option<f64>) {
            self.ensure();
            if self.query.is_null() {
                return (None, None);
            }
            if unsafe { PdhCollectQueryData(self.query) } != 0 {
                return (None, None);
            }
            (self.read_disk(), self.read_gpu())
        }

        fn read_disk(&self) -> Option<f64> {
            if self.disk.is_null() {
                return None;
            }
            let mut value: PdhFmtValue = unsafe { zeroed() };
            if unsafe {
                PdhGetFormattedCounterValue(self.disk, PDH_FMT_DOUBLE, null_mut(), &mut value)
            } != 0
                || !valid_pdh_status(value.status)
            {
                return None;
            }
            let pct = unsafe { value.value.double_value };
            pct.is_finite().then(|| (100.0 - pct).clamp(0.0, 100.0))
        }

        fn read_gpu(&self) -> Option<f64> {
            if self.gpu.is_null() {
                return None;
            }
            let mut bytes = 0;
            let mut count = 0;
            let first = unsafe {
                PdhGetFormattedCounterArrayW(
                    self.gpu,
                    PDH_FMT_DOUBLE,
                    &mut bytes,
                    &mut count,
                    null_mut(),
                )
            };
            if first != PDH_MORE_DATA || bytes == 0 {
                return None;
            }
            let mut storage = vec![0u64; (bytes as usize + 7) / 8];
            let items = storage.as_mut_ptr().cast::<PdhFmtItemW>();
            if unsafe {
                PdhGetFormattedCounterArrayW(
                    self.gpu,
                    PDH_FMT_DOUBLE,
                    &mut bytes,
                    &mut count,
                    items,
                )
            } != 0
            {
                return None;
            }
            // GPU Engine instances carry per-process utilization. Sum instances
            // sharing the same physical engine, then report the busiest engine.
            let mut engines: HashMap<String, f64> = HashMap::new();
            for i in 0..count as usize {
                let item = unsafe { &*items.add(i) };
                if !valid_pdh_status(item.value.status) {
                    continue;
                }
                let instance = unsafe { wide_to_string(item.name)? };
                if let Some(key) = gpu_engine_key(&instance) {
                    let value = unsafe { item.value.value.double_value };
                    if value.is_finite() && value >= 0.0 {
                        *engines.entry(key).or_default() += value;
                    }
                }
            }
            engines
                .values()
                .copied()
                .reduce(f64::max)
                .map(|v| v.clamp(0.0, 100.0))
        }
    }

    fn wide(value: &str) -> Vec<u16> {
        value.encode_utf16().chain(Some(0)).collect()
    }
    unsafe fn wide_to_string(value: *const u16) -> Option<String> {
        if value.is_null() {
            return None;
        }
        let mut len = 0;
        while *value.add(len) != 0 {
            len += 1;
        }
        Some(String::from_utf16_lossy(std::slice::from_raw_parts(
            value, len,
        )))
    }
    fn gpu_engine_key(instance: &str) -> Option<String> {
        fn suffix_number<'a>(instance: &'a str, marker: &str) -> Option<&'a str> {
            let suffix = instance.get(instance.find(marker)? + marker.len()..)?;
            let end = suffix.bytes().take_while(u8::is_ascii_digit).count();
            (end > 0).then_some(&suffix[..end])
        }
        let luid_start = instance.find("luid_")? + "luid_".len();
        let physical_start = instance.find("_phys_")?;
        if physical_start < luid_start {
            return None;
        }
        let luid = &instance[luid_start..physical_start];
        let physical = suffix_number(instance, "phys_");
        let engine = suffix_number(instance, "eng_");
        Some(format!("{luid}:{}:{}", physical?, engine?))
    }

    fn valid_pdh_status(status: Dword) -> bool {
        status <= 1
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn percentages_handle_zero_and_cap() {
            assert_eq!(percentage(0, 0), None);
            assert_eq!(percentage(25, 100), Some(25.0));
            assert_eq!(percentage(150, 100), Some(100.0));
        }

        #[test]
        fn cpu_delta_uses_idle_time_and_detects_resets() {
            let total_delta = 200;
            let idle_delta = 50;
            assert_eq!(
                percentage(total_delta - idle_delta, total_delta),
                Some(75.0)
            );
            assert_eq!(monotonic_delta(100, 90), None);
            assert_eq!(monotonic_delta(100, 130), Some(30.0));
        }

        #[test]
        fn gpu_names_group_processes_by_physical_engine() {
            assert_eq!(
                gpu_engine_key("pid_100_luid_0x0_0x0000_phys_0_eng_2_engtype_3D"),
                Some("0x0_0x0000:0:2".into())
            );
            assert_eq!(gpu_engine_key("pid_100_engtype_3D"), None);
        }
    }
}
