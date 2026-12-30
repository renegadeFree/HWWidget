//! Sensori di sistema per HWWidget: CPU, GPU (NVML), RAM (SMBIOS), disco e rete.
//!
//! Un solo `SensorEngine` viene campionato dal thread del chiamante: nessun thread
//! interno. Ogni sorgente degrada con grazia (valori a zero / liste vuote) se
//! l'hardware o la DLL non sono disponibili, senza mai panicare.

use std::collections::{HashMap, VecDeque};
use std::ffi::c_void;
use std::time::{Instant, SystemTime, UNIX_EPOCH};

use chrono::{SecondsFormat, Utc};
use nvml_wrapper::enum_wrappers::device::{Clock, TemperatureSensor};
use nvml_wrapper::Nvml;
use serde::Serialize;
use sysinfo::{CpuRefreshKind, Disks, MemoryRefreshKind, Networks, RefreshKind, System};
use winreg::enums::{HKEY_LOCAL_MACHINE, KEY_READ};
use winreg::RegKey;

const BYTES_PER_GB: f64 = 1073741824.0;
const MAX_HISTORY: usize = 1200;
const MIN_RATE_INTERVAL_SECONDS: f64 = 0.15;
const STICKY_THRESHOLD_BYTES_PER_SECOND: f64 = 256.0 * 1024.0;
const MAX_IF_ROWS: usize = 4096;
const CPU_KEY_PATH: &str = r"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
const PROCESSOR_INFORMATION_LEVEL: u32 = 11;
const RAW_SMBIOS_SIGNATURE: u32 = 0x5253_4D42; // 'RSMB'
const MAX_SMBIOS_BYTES: u32 = 16 * 1024 * 1024;
const FALLBACK_MHZ: f64 = 1000.0;
const MHZ_MIN: f64 = 50.0;
const MHZ_MAX: f64 = 20000.0;

// ---------------------------------------------------------------------------
// Contratto pubblico (campi JSON camelCase)
// ---------------------------------------------------------------------------

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct CoreLoad {
    pub name: String,
    pub percent: f64,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct EngineLoad {
    pub name: String,
    pub percent: f64,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct VolumeInfo {
    pub name: String,
    pub total_gb: f64,
    pub free_gb: f64,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct NetworkInterfaceInfo {
    pub alias: String,
    pub description: String,
    pub link_bits_per_second: f64,
    pub is_physical: bool,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct CpuMetrics {
    pub usage_percent: f64,
    pub current_mhz: f64,
    pub max_mhz: f64,
    /// Potenza del package RAPL in watt (contatore `\Energy Meter(*)\Power`); assente
    /// se il sistema non espone il misuratore di energia.
    pub power_w: Option<f64>,
    pub name: String,
    pub cores: Vec<CoreLoad>,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct GpuMetrics {
    pub available: bool,
    pub name: String,
    pub usage_percent: f64,
    pub memory_utilization_percent: f64,
    pub vram_used_gb: f64,
    pub vram_total_gb: f64,
    pub temperature_c: f64,
    pub power_w: f64,
    pub power_limit_w: f64,
    pub clock_mhz: f64,
    pub device_count: u32,
    pub engines: Vec<EngineLoad>,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct RamMetrics {
    pub used_gb: f64,
    pub total_gb: f64,
    pub usage_percent: f64,
    pub speed_text: String,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct DiskMetrics {
    pub available: bool,
    pub read_bytes_per_second: f64,
    pub write_bytes_per_second: f64,
    /// Temperatura del disco che ospita il volume di sistema (°C), assente se il
    /// driver non risponde alla query di temperatura.
    pub temperature_c: Option<f64>,
    /// Giri al minuto: leggibili solo via SMART/ATA con privilegi amministrativi
    /// (come il servizio privilegiato di Argus); per NVMe non esiste. `None` = n/d.
    pub rpm: Option<u32>,
    pub volumes: Vec<VolumeInfo>,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct NetworkMetrics {
    pub down_bytes_per_second: f64,
    pub up_bytes_per_second: f64,
    pub link_bits_per_second: f64,
    pub adapter_name: String,
    pub adapter_description: String,
    pub interfaces: Vec<NetworkInterfaceInfo>,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct SensorSnapshot {
    pub captured_utc: String,
    pub cpu: CpuMetrics,
    pub gpu: GpuMetrics,
    pub ram: RamMetrics,
    pub disk: DiskMetrics,
    pub network: NetworkMetrics,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct SeriesPoint {
    /// Timestamp epoch in millisecondi.
    pub t: f64,
    pub v: f64,
}

#[derive(Serialize, Clone, Debug, Default)]
#[serde(rename_all = "camelCase")]
pub struct History {
    pub cpu: Vec<SeriesPoint>,
    pub cpu_power: Vec<SeriesPoint>,
    pub gpu_usage: Vec<SeriesPoint>,
    pub gpu_temp: Vec<SeriesPoint>,
    pub gpu_vram: Vec<SeriesPoint>,
    pub gpu_power: Vec<SeriesPoint>,
    pub gpu_clock: Vec<SeriesPoint>,
    pub ram: Vec<SeriesPoint>,
    pub disk_read: Vec<SeriesPoint>,
    pub disk_write: Vec<SeriesPoint>,
    pub disk_temp: Vec<SeriesPoint>,
    pub net_down: Vec<SeriesPoint>,
    pub net_up: Vec<SeriesPoint>,
}

// ---------------------------------------------------------------------------
// Sanitizzazione
// ---------------------------------------------------------------------------

/// Sostituisce NaN/infiniti con zero.
fn sanitize_finite(value: f64) -> f64 {
    if value.is_finite() {
        value
    } else {
        0.0
    }
}

/// Valore finito e non negativo (byte/s, GB, MHz, watt, °C).
fn sanitize_nonneg(value: f64) -> f64 {
    sanitize_finite(value).max(0.0)
}

/// Percentuale finita nell'intervallo [0, 100].
fn clamp_percent(value: f64) -> f64 {
    sanitize_finite(value).clamp(0.0, 100.0)
}

// ---------------------------------------------------------------------------
// Storico: ring buffer per serie
// ---------------------------------------------------------------------------

#[derive(Default)]
struct SeriesRing {
    points: VecDeque<SeriesPoint>,
}

impl SeriesRing {
    fn push(&mut self, t: f64, v: f64) {
        self.points.push_back(SeriesPoint {
            t: sanitize_nonneg(t),
            v: sanitize_nonneg(v),
        });
        while self.points.len() > MAX_HISTORY {
            self.points.pop_front();
        }
    }

    fn since(&self, cutoff_ms: f64) -> Vec<SeriesPoint> {
        self.points
            .iter()
            .filter(|point| point.t >= cutoff_ms)
            .cloned()
            .collect()
    }
}

#[derive(Default)]
struct HistoryBuffer {
    cpu: SeriesRing,
    cpu_power: SeriesRing,
    gpu_usage: SeriesRing,
    gpu_temp: SeriesRing,
    gpu_vram: SeriesRing,
    gpu_power: SeriesRing,
    gpu_clock: SeriesRing,
    ram: SeriesRing,
    disk_read: SeriesRing,
    disk_write: SeriesRing,
    disk_temp: SeriesRing,
    net_down: SeriesRing,
    net_up: SeriesRing,
}

impl HistoryBuffer {
    fn push(&mut self, t: f64, snapshot: &SensorSnapshot) {
        self.cpu.push(t, snapshot.cpu.usage_percent);
        self.cpu_power.push(t, snapshot.cpu.power_w.unwrap_or(0.0));
        self.gpu_usage.push(t, snapshot.gpu.usage_percent);
        self.gpu_temp.push(t, snapshot.gpu.temperature_c);
        self.gpu_vram.push(t, snapshot.gpu.vram_used_gb);
        self.gpu_power.push(t, snapshot.gpu.power_w);
        self.gpu_clock.push(t, snapshot.gpu.clock_mhz);
        self.ram.push(t, snapshot.ram.usage_percent);
        self.disk_read.push(t, snapshot.disk.read_bytes_per_second);
        self.disk_write.push(t, snapshot.disk.write_bytes_per_second);
        self.disk_temp.push(t, snapshot.disk.temperature_c.unwrap_or(0.0));
        self.net_down.push(t, snapshot.network.down_bytes_per_second);
        self.net_up.push(t, snapshot.network.up_bytes_per_second);
    }

    fn snapshot(&self, cutoff_ms: f64) -> History {
        History {
            cpu: self.cpu.since(cutoff_ms),
            cpu_power: self.cpu_power.since(cutoff_ms),
            gpu_usage: self.gpu_usage.since(cutoff_ms),
            gpu_temp: self.gpu_temp.since(cutoff_ms),
            gpu_vram: self.gpu_vram.since(cutoff_ms),
            gpu_power: self.gpu_power.since(cutoff_ms),
            gpu_clock: self.gpu_clock.since(cutoff_ms),
            ram: self.ram.since(cutoff_ms),
            disk_read: self.disk_read.since(cutoff_ms),
            disk_write: self.disk_write.since(cutoff_ms),
            disk_temp: self.disk_temp.since(cutoff_ms),
            net_down: self.net_down.since(cutoff_ms),
            net_up: self.net_up.since(cutoff_ms),
        }
    }
}

// ---------------------------------------------------------------------------
// Engine
// ---------------------------------------------------------------------------

pub struct SensorEngine {
    system: System,
    disks: Disks,
    networks: Networks,
    nvml: Option<Nvml>,
    cpu_name: String,
    cpu_registry_mhz: f64,
    cpu_power_max_mhz: f64,
    cpu_max_observed_mhz: f64,
    cpu_current_mhz: f64,
    cpu_power: Option<CpuPowerMeter>,
    ram_speed_text: String,
    gpu_name: String,
    gpu_device_count: u32,
    gpu_power_limit_w: f64,
    disk_last_rate: (f64, f64),
    system_disk: Option<u32>,
    last_network: Option<NetworkMetrics>,
    chosen_luid: u64,
    last_rates_instant: Instant,
    history: HistoryBuffer,
    last_timestamp_ms: f64,
    last_snapshot: Option<SensorSnapshot>,
}

impl Default for SensorEngine {
    fn default() -> Self {
        Self::new()
    }
}

impl SensorEngine {
    pub fn new() -> Self {
        let system = System::new_with_specifics(
            RefreshKind::nothing()
                .with_cpu(CpuRefreshKind::everything())
                .with_memory(MemoryRefreshKind::nothing().with_ram()),
        );

        let mut disks = Disks::new_with_refreshed_list();
        // Il primo `Disk::usage()` riporterebbe il cumulativo dall'avvio: lo consumiamo
        // subito, così il primo campione utile parte da un delta reale.
        disks.refresh(true);
        let networks = Networks::new_with_refreshed_list();

        let (cpu_name, cpu_registry_mhz) = read_cpu_registry();
        let (power_current, power_max) = read_processor_power_info();
        let cpu_current_mhz = if plausible_mhz(power_current) {
            power_current
        } else if plausible_mhz(cpu_registry_mhz) {
            cpu_registry_mhz
        } else {
            FALLBACK_MHZ
        };

        let ram_speed_text = read_memory_speed_text();

        let mut nvml = Nvml::init().ok();
        let mut gpu_name = String::new();
        let mut gpu_device_count = 0u32;
        let mut gpu_power_limit_w = 0.0f64;
        let mut gpu_ok = false;
        if let Some(api) = nvml.as_ref() {
            if let Ok(count) = api.device_count() {
                if count > 0 {
                    if let Ok(device) = api.device_by_index(0) {
                        gpu_device_count = count;
                        gpu_name = device
                            .name()
                            .map(|name| name.trim().to_string())
                            .unwrap_or_default();
                        if gpu_name.is_empty() {
                            gpu_name = "GPU".to_string();
                        }
                        gpu_power_limit_w = match device.power_management_limit() {
                            Ok(mw) if mw > 0 => mw as f64 / 1000.0,
                            _ => match device.power_management_limit_default() {
                                Ok(mw) => mw as f64 / 1000.0,
                                Err(_) => 0.0,
                            },
                        };
                        gpu_ok = true;
                    }
                }
            }
        }
        if !gpu_ok {
            nvml = None;
            gpu_name.clear();
            gpu_device_count = 0;
            gpu_power_limit_w = 0.0;
        }

        let mut engine = Self {
            system,
            disks,
            networks,
            nvml,
            cpu_name,
            cpu_registry_mhz,
            cpu_power_max_mhz: if plausible_mhz(power_max) { power_max } else { 0.0 },
            cpu_max_observed_mhz: 0.0,
            cpu_current_mhz,
            cpu_power: CpuPowerMeter::new(),
            ram_speed_text,
            gpu_name,
            gpu_device_count,
            gpu_power_limit_w,
            disk_last_rate: (0.0, 0.0),
            system_disk: system_disk_index(),
            last_network: None,
            chosen_luid: 0,
            last_rates_instant: Instant::now(),
            history: HistoryBuffer::default(),
            last_timestamp_ms: 0.0,
            last_snapshot: None,
        };
        // Primo campionamento immediato: `last_snapshot()` è subito disponibile.
        engine.sample();
        engine
    }

    pub fn sample(&mut self) -> SensorSnapshot {
        let now = Instant::now();
        let dt = now.duration_since(self.last_rates_instant).as_secs_f64();
        let allow_rate = dt.is_finite() && dt >= MIN_RATE_INTERVAL_SECONDS;

        let cpu = self.sample_cpu();
        let gpu = self.sample_gpu();
        let ram = self.sample_ram();
        let disk = self.sample_disk(dt, allow_rate);
        let network = self.sample_network(dt, allow_rate);
        if allow_rate {
            self.last_rates_instant = now;
        }

        let snapshot = SensorSnapshot {
            captured_utc: Utc::now().to_rfc3339_opts(SecondsFormat::Millis, true),
            cpu,
            gpu,
            ram,
            disk,
            network,
        };

        let t = now_epoch_ms();
        self.history.push(t, &snapshot);
        self.last_timestamp_ms = t;
        self.last_snapshot = Some(snapshot.clone());
        snapshot
    }

    /// Ultimi `seconds` secondi di storico; `seconds == 0` restituisce serie vuote.
    pub fn history(&self, seconds: u32) -> History {
        if seconds == 0 || self.last_timestamp_ms <= 0.0 {
            return History::default();
        }
        let cutoff = self.last_timestamp_ms - seconds as f64 * 1000.0;
        self.history.snapshot(cutoff)
    }

    #[allow(dead_code)]
    pub fn last_snapshot(&self) -> Option<SensorSnapshot> {
        self.last_snapshot.clone()
    }

    // ------------------------------------------------------------------ CPU

    fn sample_cpu(&mut self) -> CpuMetrics {
        let (power_current, power_max) = read_processor_power_info();
        if plausible_mhz(power_max) && power_max > self.cpu_power_max_mhz {
            self.cpu_power_max_mhz = power_max;
        }
        if plausible_mhz(power_current) {
            self.cpu_current_mhz = power_current;
        }
        if !plausible_mhz(self.cpu_current_mhz) {
            self.cpu_current_mhz = if plausible_mhz(self.cpu_registry_mhz) {
                self.cpu_registry_mhz
            } else if plausible_mhz(self.cpu_power_max_mhz) {
                self.cpu_power_max_mhz
            } else {
                FALLBACK_MHZ
            };
        }
        if self.cpu_current_mhz > self.cpu_max_observed_mhz {
            self.cpu_max_observed_mhz = self.cpu_current_mhz;
        }

        let base_max = if plausible_mhz(self.cpu_registry_mhz) {
            self.cpu_registry_mhz
        } else if plausible_mhz(self.cpu_power_max_mhz) {
            self.cpu_power_max_mhz
        } else {
            FALLBACK_MHZ
        };
        let max_mhz = base_max.max(self.cpu_max_observed_mhz).clamp(MHZ_MIN, MHZ_MAX);

        self.system.refresh_cpu_usage();
        let usage_percent = clamp_percent(self.system.global_cpu_usage() as f64);
        let power_w = self.cpu_power.as_mut().and_then(|meter| meter.read());
        let cores = self
            .system
            .cpus()
            .iter()
            .enumerate()
            .map(|(index, cpu)| CoreLoad {
                name: format!("Core {index}"),
                percent: clamp_percent(cpu.cpu_usage() as f64),
            })
            .collect();

        CpuMetrics {
            usage_percent,
            current_mhz: sanitize_nonneg(self.cpu_current_mhz),
            max_mhz: sanitize_nonneg(max_mhz),
            power_w,
            name: self.cpu_name.clone(),
            cores,
        }
    }

    // ------------------------------------------------------------------ GPU

    fn sample_gpu(&self) -> GpuMetrics {
        let Some(api) = self.nvml.as_ref() else {
            return GpuMetrics::default();
        };
        let Ok(device) = api.device_by_index(0) else {
            return GpuMetrics::default();
        };

        let mut metrics = GpuMetrics {
            available: true,
            name: self.gpu_name.clone(),
            device_count: self.gpu_device_count,
            ..GpuMetrics::default()
        };

        if let Ok(utilization) = device.utilization_rates() {
            metrics.usage_percent = clamp_percent(utilization.gpu as f64);
            metrics.memory_utilization_percent = clamp_percent(utilization.memory as f64);
        }
        if let Ok(memory) = device.memory_info() {
            if memory.total > 0 {
                metrics.vram_total_gb = sanitize_nonneg(memory.total as f64 / BYTES_PER_GB);
                metrics.vram_used_gb = sanitize_nonneg(memory.used as f64 / BYTES_PER_GB);
            }
        }
        if let Ok(celsius) = device.temperature(TemperatureSensor::Gpu) {
            metrics.temperature_c = sanitize_nonneg(celsius as f64);
        }
        if let Ok(milliwatts) = device.power_usage() {
            metrics.power_w = sanitize_nonneg(milliwatts as f64 / 1000.0);
        }
        metrics.power_limit_w = sanitize_nonneg(match device.power_management_limit() {
            Ok(mw) if mw > 0 => mw as f64 / 1000.0,
            _ => self.gpu_power_limit_w,
        });
        if let Ok(mhz) = device.clock_info(Clock::Graphics) {
            metrics.clock_mhz = sanitize_nonneg(mhz as f64);
        }
        metrics.engines = Vec::new();
        metrics
    }

    // ------------------------------------------------------------------ RAM

    fn sample_ram(&mut self) -> RamMetrics {
        self.system.refresh_memory();
        let total = self.system.total_memory();
        let used = self.system.used_memory();
        if total == 0 {
            return RamMetrics {
                speed_text: self.ram_speed_text.clone(),
                ..RamMetrics::default()
            };
        }
        let total_gb = sanitize_nonneg(total as f64 / BYTES_PER_GB);
        let used_gb = sanitize_nonneg(used as f64 / BYTES_PER_GB);
        let usage_percent = if total_gb > 0.0 {
            clamp_percent(used_gb * 100.0 / total_gb)
        } else {
            0.0
        };
        RamMetrics {
            used_gb,
            total_gb,
            usage_percent,
            speed_text: self.ram_speed_text.clone(),
        }
    }

    // ------------------------------------------------------------------ disco

    fn sample_disk(&mut self, dt: f64, allow_rate: bool) -> DiskMetrics {
        if allow_rate {
            self.disks.refresh(true);
            let mut read_delta = 0u64;
            let mut write_delta = 0u64;
            for disk in self.disks.list() {
                let usage = disk.usage();
                read_delta = read_delta.saturating_add(usage.read_bytes);
                write_delta = write_delta.saturating_add(usage.written_bytes);
            }
            if dt > 0.0 && dt.is_finite() {
                self.disk_last_rate = (
                    sanitize_nonneg(read_delta as f64 / dt),
                    sanitize_nonneg(write_delta as f64 / dt),
                );
            }
        }

        let mut available = false;
        let mut volumes = Vec::new();
        for disk in self.disks.list() {
            let usage = disk.usage();
            if usage.total_read_bytes > 0
                || usage.total_written_bytes > 0
                || usage.read_bytes > 0
                || usage.written_bytes > 0
            {
                available = true;
            }
            if disk.is_removable() {
                continue;
            }
            let total_bytes = disk.total_space();
            if total_bytes == 0 {
                continue;
            }
            let mount = disk.mount_point().to_string_lossy();
            let mut name = mount.trim_end_matches('\\').trim().to_string();
            if name.is_empty() {
                name = disk.name().to_string_lossy().trim().to_string();
            }
            if name.is_empty() {
                continue;
            }
            volumes.push(VolumeInfo {
                name,
                total_gb: sanitize_nonneg(total_bytes as f64 / BYTES_PER_GB),
                free_gb: sanitize_nonneg(disk.available_space() as f64 / BYTES_PER_GB),
            });
        }
        volumes.sort_by_key(|volume| volume.name.to_lowercase());
        let temperature_c = self.system_disk.and_then(read_disk_temperature);

        DiskMetrics {
            available,
            read_bytes_per_second: self.disk_last_rate.0,
            write_bytes_per_second: self.disk_last_rate.1,
            temperature_c,
            rpm: None,
            volumes,
        }
    }

    // ------------------------------------------------------------------ rete

    fn sample_network(&mut self, dt: f64, allow_rate: bool) -> NetworkMetrics {
        if !allow_rate {
            if let Some(last) = self.last_network.clone() {
                let rows = read_if_rows();
                if rows.is_empty() {
                    return last;
                }
                let mut updated = last;
                updated.interfaces = rows
                    .iter()
                    .map(|row| NetworkInterfaceInfo {
                        alias: row.alias.clone(),
                        description: row.description.clone(),
                        link_bits_per_second: sanitize_nonneg(row.link_bits_per_second),
                        is_physical: row.is_physical,
                    })
                    .collect();
                return updated;
            }
        }

        if allow_rate {
            self.networks.refresh(true);
        }
        let delta_list: Vec<(String, u64, u64)> = self
            .networks
            .list()
            .iter()
            .map(|(alias, data)| (alias.clone(), data.received(), data.transmitted()))
            .collect();

        let rows = read_if_rows();
        let metrics = if rows.is_empty() {
            build_network_from_sysinfo(&delta_list, dt, allow_rate)
        } else {
            let delta_map: HashMap<String, (u64, u64)> = delta_list
                .iter()
                .map(|(alias, rx, tx)| (alias.to_lowercase(), (*rx, *tx)))
                .collect();
            build_network_from_rows(
                &rows,
                &delta_map,
                dt,
                allow_rate,
                &mut self.chosen_luid,
            )
        };
        self.last_network = Some(metrics.clone());
        metrics
    }
}

// ---------------------------------------------------------------------------
// CPU: registro e CallNtPowerInformation
// ---------------------------------------------------------------------------

#[repr(C)]
#[derive(Clone, Copy, Default)]
#[allow(dead_code)]
struct ProcessorPowerInformation {
    number: u32,
    max_mhz: u32,
    current_mhz: u32,
    mhz_limit: u32,
    max_idle_state: u32,
    current_idle_state: u32,
}

#[link(name = "powrprof")]
unsafe extern "system" {
    fn CallNtPowerInformation(
        information_level: u32,
        input_buffer: *mut c_void,
        input_buffer_length: u32,
        output_buffer: *mut c_void,
        output_buffer_length: u32,
    ) -> i32;
}

fn plausible_mhz(mhz: f64) -> bool {
    mhz.is_finite() && (MHZ_MIN..=MHZ_MAX).contains(&mhz)
}

fn read_cpu_registry() -> (String, f64) {
    let hklm = RegKey::predef(HKEY_LOCAL_MACHINE);
    let Ok(key) = hklm.open_subkey_with_flags(CPU_KEY_PATH, KEY_READ) else {
        return ("CPU".to_string(), 0.0);
    };

    let mut name = key
        .get_value::<String, _>("ProcessorNameString")
        .map(|raw| raw.replace('\0', " ").trim().to_string())
        .unwrap_or_default();
    if name.is_empty() {
        name = "CPU".to_string();
    }

    let mut mhz = 0.0;
    for value_name in ["~MHz", "MaxClockSpeed"] {
        let candidate = match key.get_value::<u32, _>(value_name) {
            Ok(value) => Some(value as f64),
            Err(_) => key
                .get_value::<String, _>(value_name)
                .ok()
                .and_then(|text| text.trim().parse::<f64>().ok()),
        };
        if let Some(value) = candidate {
            if plausible_mhz(value) {
                mhz = value;
                break;
            }
        }
    }
    (name, mhz)
}

/// Media dei `CurrentMhz` e massimo dei `MaxMhz` su tutti i processori logici.
fn read_processor_power_info() -> (f64, f64) {
    let slots = std::thread::available_parallelism()
        .map(|count| count.get())
        .unwrap_or(1)
        .max(1);
    let mut buffer = vec![ProcessorPowerInformation::default(); slots];
    let bytes = (slots * std::mem::size_of::<ProcessorPowerInformation>()) as u32;
    let status = unsafe {
        CallNtPowerInformation(
            PROCESSOR_INFORMATION_LEVEL,
            std::ptr::null_mut(),
            0,
            buffer.as_mut_ptr() as *mut c_void,
            bytes,
        )
    };
    if status != 0 {
        return (0.0, 0.0);
    }

    let mut sum = 0.0;
    let mut count = 0u32;
    let mut max_mhz = 0u32;
    for info in &buffer {
        if info.current_mhz > 0 {
            sum += info.current_mhz as f64;
            count += 1;
        }
        if info.max_mhz > max_mhz {
            max_mhz = info.max_mhz;
        }
    }
    let current = if count > 0 { sum / count as f64 } else { 0.0 };
    (current, max_mhz as f64)
}

// ---------------------------------------------------------------------------
// CPU: potenza dal misuratore di energia Windows (PDH `\Energy Meter(*)\Power`)
// ---------------------------------------------------------------------------

const PDH_FMT_DOUBLE: u32 = 0x0000_0200;
const PDH_MORE_DATA: u32 = 0x8000_07D2;

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct PdhFmtCounterValue {
    status: u32,
    double: f64,
}

#[repr(C)]
struct PdhFmtCounterValueItem {
    name: *const u16,
    value: PdhFmtCounterValue,
}

#[link(name = "pdh")]
unsafe extern "system" {
    fn PdhOpenQueryW(data_source: *const u16, user_data: usize, query: *mut isize) -> u32;
    fn PdhAddEnglishCounterW(
        query: isize,
        path: *const u16,
        user_data: usize,
        counter: *mut isize,
    ) -> u32;
    fn PdhCollectQueryData(query: isize) -> u32;
    fn PdhGetFormattedCounterArrayW(
        counter: isize,
        format: u32,
        buffer_size: *mut u32,
        item_count: *mut u32,
        buffer: *mut u8,
    ) -> u32;
    fn PdhCloseQuery(query: isize) -> u32;
}

/// Potenza RAPL del package CPU in watt (stessa sorgente di `cpuPower` di Argus).
/// `\Energy Meter(*)\Power` espone in mW le istanze `RAPL_Package0_PKG` (package) e
/// `RAPL_Package0_CoreN_CORE` (core); se il package manca si sommano i core.
/// Il contatore è un rate: la prima raccolta serve solo ad armarlo.
struct CpuPowerMeter {
    query: isize,
    counter: isize,
}

impl CpuPowerMeter {
    fn new() -> Option<Self> {
        let path: Vec<u16> = "\\Energy Meter(*)\\Power"
            .encode_utf16()
            .chain(std::iter::once(0))
            .collect();
        let mut query: isize = 0;
        if unsafe { PdhOpenQueryW(std::ptr::null(), 0, &mut query) } != 0 {
            return None;
        }
        let mut counter: isize = 0;
        if unsafe { PdhAddEnglishCounterW(query, path.as_ptr(), 0, &mut counter) } != 0 {
            unsafe { PdhCloseQuery(query) };
            return None;
        }
        let _ = unsafe { PdhCollectQueryData(query) };
        Some(Self { query, counter })
    }

    fn read(&mut self) -> Option<f64> {
        if unsafe { PdhCollectQueryData(self.query) } != 0 {
            return None;
        }
        let mut size: u32 = 0;
        let mut count: u32 = 0;
        let first = unsafe {
            PdhGetFormattedCounterArrayW(
                self.counter,
                PDH_FMT_DOUBLE,
                &mut size,
                &mut count,
                std::ptr::null_mut(),
            )
        };
        if first != PDH_MORE_DATA || size == 0 || count == 0 {
            return None;
        }
        let mut buffer = vec![0u8; size as usize];
        let rc = unsafe {
            PdhGetFormattedCounterArrayW(
                self.counter,
                PDH_FMT_DOUBLE,
                &mut size,
                &mut count,
                buffer.as_mut_ptr(),
            )
        };
        if rc != 0 {
            return None;
        }
        let mut items: Vec<(String, f64)> = Vec::with_capacity(count as usize);
        for index in 0..count as usize {
            let item = unsafe {
                &*(buffer
                    .as_ptr()
                    .add(index * std::mem::size_of::<PdhFmtCounterValueItem>())
                    as *const PdhFmtCounterValueItem)
            };
            if item.name.is_null() || item.value.status != 0 {
                continue;
            }
            let mut len = 0usize;
            while unsafe { *item.name.add(len) } != 0 {
                len += 1;
            }
            let name = String::from_utf16_lossy(unsafe {
                std::slice::from_raw_parts(item.name, len)
            });
            items.push((name, item.value.double));
        }
        cpu_power_watts(&items)
    }
}

impl Drop for CpuPowerMeter {
    fn drop(&mut self) {
        unsafe { PdhCloseQuery(self.query) };
    }
}

/// Istanze RAPL in mW → watt del package (`*_PKG`); se il package manca, somma i
/// core (`*_CORE`). Le istanze `_Total` (0) e i valori non validi sono ignorati.
fn cpu_power_watts(items: &[(String, f64)]) -> Option<f64> {
    let mut package = 0.0f64;
    let mut cores = 0.0f64;
    let mut has_package = false;
    for (name, value) in items {
        let mw = *value;
        if !mw.is_finite() || mw < 0.0 {
            continue;
        }
        let name = name.to_ascii_uppercase();
        if name.ends_with("_PKG") {
            package += mw;
            has_package = true;
        } else if name.ends_with("_CORE") {
            cores += mw;
        }
    }
    let milliwatts = if has_package { package } else { cores };
    (milliwatts > 0.0).then(|| sanitize_nonneg(milliwatts / 1000.0))
}

// ---------------------------------------------------------------------------
// Disco: temperatura (IOCTL_STORAGE_QUERY_PROPERTY) del disco di sistema
// ---------------------------------------------------------------------------

const IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS: u32 = 0x0056_0000;
const IOCTL_STORAGE_QUERY_PROPERTY: u32 = 0x002D_1400;
const STORAGE_DEVICE_TEMPERATURE_PROPERTY: u32 = 52;
const FILE_SHARE_READ_WRITE: u32 = 3;
const OPEN_EXISTING: u32 = 3;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateFileW(
        name: *const u16,
        access: u32,
        share: u32,
        sa: *mut c_void,
        disposition: u32,
        flags: u32,
        template: *mut c_void,
    ) -> *mut c_void;
    fn DeviceIoControl(
        handle: *mut c_void,
        code: u32,
        in_buffer: *mut c_void,
        in_size: u32,
        out_buffer: *mut c_void,
        out_size: u32,
        returned: *mut u32,
        overlapped: *mut c_void,
    ) -> i32;
    fn CloseHandle(handle: *mut c_void) -> i32;
}

/// Apre un dispositivo `\\.\...` in sola query (accesso 0: basta per gli IOCTL usati).
fn open_device(path: &str) -> Option<*mut c_void> {
    let wide: Vec<u16> = path.encode_utf16().chain(std::iter::once(0)).collect();
    let handle = unsafe {
        CreateFileW(
            wide.as_ptr(),
            0,
            FILE_SHARE_READ_WRITE,
            std::ptr::null_mut(),
            OPEN_EXISTING,
            0,
            std::ptr::null_mut(),
        )
    };
    if handle.is_null() || handle as isize == -1 {
        None
    } else {
        Some(handle)
    }
}

/// Numero del disco fisico che ospita il volume di sistema (es. `C:` → disco 4).
fn system_disk_index() -> Option<u32> {
    let drive = std::env::var("SystemDrive").unwrap_or_else(|_| "C:".to_string());
    let handle = open_device(&format!("\\\\.\\{drive}"))?;
    let mut buffer = [0u8; 1024];
    let mut returned: u32 = 0;
    let ok = unsafe {
        DeviceIoControl(
            handle,
            IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS,
            std::ptr::null_mut(),
            0,
            buffer.as_mut_ptr() as *mut c_void,
            buffer.len() as u32,
            &mut returned,
            std::ptr::null_mut(),
        )
    };
    unsafe { CloseHandle(handle) };
    // VOLUME_DISK_EXTENTS: NumberOfDiskExtents a +0, Extents[0].DiskNumber a +8.
    if ok == 0 || returned < 12 {
        return None;
    }
    let count = u32::from_le_bytes([buffer[0], buffer[1], buffer[2], buffer[3]]);
    if count == 0 {
        return None;
    }
    Some(u32::from_le_bytes([buffer[8], buffer[9], buffer[10], buffer[11]]))
}

/// Temperatura del disco fisico `disk` via `StorageDeviceTemperatureProperty`:
/// `STORAGE_TEMPERATURE_DATA_DESCRIPTOR` (InfoCount a +12, TemperatureInfo[0] a +24,
/// `Temperature` i16 a +26). Stesso IOCTL in-process usato da Argus.
fn read_disk_temperature(disk: u32) -> Option<f64> {
    let handle = open_device(&format!("\\\\.\\PhysicalDrive{disk}"))?;
    let mut query = [0u8; 12];
    query[0..4].copy_from_slice(&STORAGE_DEVICE_TEMPERATURE_PROPERTY.to_le_bytes());
    let mut buffer = [0u8; 1024];
    let mut returned: u32 = 0;
    let ok = unsafe {
        DeviceIoControl(
            handle,
            IOCTL_STORAGE_QUERY_PROPERTY,
            query.as_mut_ptr() as *mut c_void,
            query.len() as u32,
            buffer.as_mut_ptr() as *mut c_void,
            buffer.len() as u32,
            &mut returned,
            std::ptr::null_mut(),
        )
    };
    unsafe { CloseHandle(handle) };
    if ok == 0 {
        return None;
    }
    parse_disk_temperature(&buffer, returned)
}

/// `STORAGE_TEMPERATURE_DATA_DESCRIPTOR`: InfoCount a +12, `TemperatureInfo[0]` a +24,
/// `Temperature` (i16, °C) a +26; dimensione minima 40 byte. Valori fuori 1..=120 °C
/// (es. 0x8000 = non riportato) sono scartati.
fn parse_disk_temperature(buffer: &[u8], returned: u32) -> Option<f64> {
    if returned < 40 || buffer.len() < 40 {
        return None;
    }
    let count = u16::from_le_bytes([buffer[12], buffer[13]]);
    if count == 0 {
        return None;
    }
    let temperature = i16::from_le_bytes([buffer[26], buffer[27]]);
    if (1..=120).contains(&temperature) {
        Some(temperature as f64)
    } else {
        None
    }
}

// ---------------------------------------------------------------------------
// RAM: SMBIOS (GetSystemFirmwareTable 'RSMB')
// ---------------------------------------------------------------------------

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetSystemFirmwareTable(
        provider_signature: u32,
        table_id: u32,
        buffer: *mut u8,
        buffer_size: u32,
    ) -> u32;
}

fn read_memory_speed_text() -> String {
    let required = unsafe { GetSystemFirmwareTable(RAW_SMBIOS_SIGNATURE, 0, std::ptr::null_mut(), 0) };
    if !(8..=MAX_SMBIOS_BYTES).contains(&required) {
        return String::new();
    }
    let mut raw = vec![0u8; required as usize];
    let written = unsafe {
        GetSystemFirmwareTable(
            RAW_SMBIOS_SIGNATURE,
            0,
            raw.as_mut_ptr(),
            required,
        )
    };
    if written < 8 || written > required {
        return String::new();
    }
    raw.truncate(written as usize);
    memory_speed_text(&raw)
}

/// Parser di RawSMBIOSData (header 8 byte + strutture SMBIOS).
fn memory_speed_text(raw: &[u8]) -> String {
    if raw.len() < 8 {
        return String::new();
    }
    let length = u32::from_le_bytes([raw[4], raw[5], raw[6], raw[7]]) as usize;
    if length == 0 {
        return String::new();
    }
    let available = length.min(raw.len() - 8);
    if available == 0 {
        return String::new();
    }
    memory_speed_text_from_table(&raw[8..8 + available])
}

fn memory_speed_text_from_table(table: &[u8]) -> String {
    const MEMORY_DEVICE_TYPE: u8 = 17;
    const FORMATTED_HEADER_SIZE: usize = 4;
    const SPEED_OFFSET: usize = 0x15;
    const CONFIGURED_CLOCK_OFFSET: usize = 0x20;
    const MIN_LENGTH_FOR_SPEED: usize = 0x17;
    const MIN_LENGTH_FOR_CONFIGURED: usize = 0x22;
    const UNKNOWN_SPEED: u16 = 0xFFFF;

    let mut min = i32::MAX;
    let mut max = 0i32;
    let mut found = 0u32;
    let mut position = 0usize;

    while position + FORMATTED_HEADER_SIZE <= table.len() {
        let structure_type = table[position];
        let formatted_length = table[position + 1] as usize;
        if formatted_length < FORMATTED_HEADER_SIZE {
            break;
        }
        let Some(formatted_end) = position.checked_add(formatted_length) else {
            break;
        };
        if formatted_end > table.len() {
            break;
        }

        if structure_type == MEMORY_DEVICE_TYPE {
            let mut speed = 0u16;
            if formatted_length >= MIN_LENGTH_FOR_CONFIGURED {
                let configured = read_u16(table, position + CONFIGURED_CLOCK_OFFSET);
                if configured > 0 && configured != UNKNOWN_SPEED {
                    speed = configured;
                }
            }
            if speed == 0 && formatted_length >= MIN_LENGTH_FOR_SPEED {
                let rated = read_u16(table, position + SPEED_OFFSET);
                if rated > 0 && rated != UNKNOWN_SPEED {
                    speed = rated;
                }
            }
            if speed > 0 && speed != UNKNOWN_SPEED {
                let value = speed as i32;
                min = min.min(value);
                max = max.max(value);
                found += 1;
            }
        }

        let next = skip_string_set(table, formatted_end);
        if next <= position {
            break;
        }
        position = next;
    }

    if found == 0 {
        String::new()
    } else if min == max {
        format!("{max} MT/s")
    } else {
        format!("{min}\u{2013}{max} MT/s")
    }
}

fn read_u16(table: &[u8], offset: usize) -> u16 {
    let Some(end) = offset.checked_add(2) else {
        return 0;
    };
    if end > table.len() {
        return 0;
    }
    u16::from_le_bytes([table[offset], table[offset + 1]])
}

fn skip_string_set(table: &[u8], start: usize) -> usize {
    if start >= table.len() {
        return table.len();
    }
    let mut index = start;
    while index + 1 < table.len() {
        if table[index] == 0 && table[index + 1] == 0 {
            return index + 2;
        }
        index += 1;
    }
    table.len()
}

// ---------------------------------------------------------------------------
// Rete: GetIfTable2 (iphlpapi)
// ---------------------------------------------------------------------------

#[repr(C)]
#[allow(dead_code)]
struct MibIfRow2 {
    interface_luid: u64,
    interface_index: u32,
    interface_guid: [u8; 16],
    alias: [u16; 257],
    description: [u16; 257],
    physical_address_length: u32,
    physical_address: [u8; 32],
    permanent_physical_address: [u8; 32],
    mtu: u32,
    if_type: u32,
    tunnel_type: u32,
    media_type: u32,
    physical_medium_type: u32,
    access_type: u32,
    direction_type: u32,
    interface_and_oper_status_flags: u8,
    oper_status: u32,
    admin_status: u32,
    media_connect_state: u32,
    network_guid: [u8; 16],
    connection_type: u32,
    transmit_link_speed: u64,
    receive_link_speed: u64,
    in_octets: u64,
    in_ucast_pkts: u64,
    in_nucast_pkts: u64,
    in_discards: u64,
    in_errors: u64,
    in_unknown_protos: u64,
    in_ucast_octets: u64,
    in_multicast_octets: u64,
    in_broadcast_octets: u64,
    out_octets: u64,
    out_ucast_pkts: u64,
    out_nucast_pkts: u64,
    out_discards: u64,
    out_errors: u64,
    out_ucast_octets: u64,
    out_multicast_octets: u64,
    out_broadcast_octets: u64,
    out_qlen: u64,
}

#[repr(C)]
struct MibIfTable2 {
    num_entries: u32,
    table: [MibIfRow2; 1],
}

#[link(name = "iphlpapi")]
unsafe extern "system" {
    fn GetIfTable2(table: *mut *mut c_void) -> u32;
    fn FreeMibTable(table: *mut c_void);
}

struct MibTableGuard(*mut c_void);

impl Drop for MibTableGuard {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe { FreeMibTable(self.0) };
        }
    }
}

#[derive(Clone)]
struct IfRow {
    luid: u64,
    alias: String,
    description: String,
    link_bits_per_second: f64,
    is_physical: bool,
}

fn read_if_rows() -> Vec<IfRow> {
    let mut rows = Vec::new();
    let mut table: *mut c_void = std::ptr::null_mut();
    let status = unsafe { GetIfTable2(&mut table) };
    if status != 0 || table.is_null() {
        return rows;
    }
    let _guard = MibTableGuard(table);

    let count = unsafe { *(table as *const u32) } as usize;
    if count == 0 || count > MAX_IF_ROWS {
        return rows;
    }
    let base = unsafe {
        (table as *const u8).add(std::mem::offset_of!(MibIfTable2, table)) as *const MibIfRow2
    };
    let entries = unsafe { std::slice::from_raw_parts(base, count) };
    for entry in entries {
        if entry.oper_status != 1 || entry.media_connect_state != 1 {
            continue;
        }
        if entry.if_type == 24 || entry.tunnel_type != 0 {
            continue;
        }
        let alias = utf16_z(&entry.alias);
        let description = utf16_z(&entry.description);
        if alias.to_lowercase().contains("bluetooth") {
            continue;
        }
        if is_filter_driver(&alias) || is_filter_driver(&description) {
            continue;
        }
        let is_physical = !is_virtual(&alias) && !is_virtual(&description);
        let link = if entry.receive_link_speed > 0 {
            entry.receive_link_speed
        } else {
            entry.transmit_link_speed
        };
        rows.push(IfRow {
            luid: entry.interface_luid,
            alias,
            description,
            link_bits_per_second: link as f64,
            is_physical,
        });
    }
    rows
}

fn utf16_z(buffer: &[u16]) -> String {
    let length = buffer
        .iter()
        .position(|&value| value == 0)
        .unwrap_or(buffer.len());
    String::from_utf16_lossy(&buffer[..length])
}

fn contains_any(value: &str, needles: &[&str]) -> bool {
    let lower = value.to_lowercase();
    needles.iter().any(|needle| lower.contains(needle))
}

fn is_filter_driver(value: &str) -> bool {
    contains_any(
        value,
        &[
            "wfp",
            "lightweight filter",
            "qos packet scheduler",
            "filter driver",
        ],
    )
}

fn is_virtual(value: &str) -> bool {
    contains_any(
        value,
        &[
            "hyper-v",
            "virtual",
            "vmware",
            "virtualbox",
            "npcap",
            "loopback",
            "tailscale",
            "wireguard",
            "zerotier",
            "wintun",
            "tap-",
            "vpn",
        ],
    )
}

struct RowRate {
    row: IfRow,
    down: f64,
    up: f64,
    total: f64,
}

fn build_network_from_rows(
    rows: &[IfRow],
    deltas: &HashMap<String, (u64, u64)>,
    dt: f64,
    allow_rate: bool,
    chosen_luid: &mut u64,
) -> NetworkMetrics {
    let rates: Vec<RowRate> = rows
        .iter()
        .map(|row| {
            let (rx, tx) = deltas
                .get(&row.alias.to_lowercase())
                .copied()
                .unwrap_or((0, 0));
            let (down, up) = if allow_rate && dt > 0.0 && dt.is_finite() {
                (
                    sanitize_nonneg(rx as f64 / dt),
                    sanitize_nonneg(tx as f64 / dt),
                )
            } else {
                (0.0, 0.0)
            };
            RowRate {
                row: row.clone(),
                down,
                up,
                total: down + up,
            }
        })
        .collect();

    let any_physical = rates.iter().any(|rate| rate.row.is_physical);
    let eligible = |rate: &RowRate| !any_physical || rate.row.is_physical;

    let mut best: Option<usize> = None;
    let mut best_total = -1.0f64;
    for (index, rate) in rates.iter().enumerate() {
        if !eligible(rate) {
            continue;
        }
        if best.is_none() || rate.total > best_total {
            best = Some(index);
            best_total = rate.total;
        }
    }
    let Some(mut best_index) = best else {
        return NetworkMetrics::default();
    };

    if rates[best_index].total <= 0.0 {
        let mut fastest: Option<usize> = None;
        let mut fastest_link = 0.0f64;
        for (index, rate) in rates.iter().enumerate() {
            if !eligible(rate) {
                continue;
            }
            if fastest.is_none() || rate.row.link_bits_per_second > fastest_link {
                fastest = Some(index);
                fastest_link = rate.row.link_bits_per_second;
            }
        }
        if let Some(index) = fastest {
            best_index = index;
        }
    }

    if *chosen_luid != 0
        && rates[best_index].row.luid != *chosen_luid
        && rates[best_index].total < STICKY_THRESHOLD_BYTES_PER_SECOND
    {
        if let Some(index) = rates
            .iter()
            .position(|rate| eligible(rate) && rate.row.luid == *chosen_luid)
        {
            best_index = index;
        }
    }

    let chosen = &rates[best_index];
    *chosen_luid = chosen.row.luid;
    let adapter_name = if !chosen.row.alias.is_empty() {
        chosen.row.alias.clone()
    } else if !chosen.row.description.is_empty() {
        chosen.row.description.clone()
    } else {
        "n/d".to_string()
    };

    NetworkMetrics {
        down_bytes_per_second: sanitize_nonneg(chosen.down),
        up_bytes_per_second: sanitize_nonneg(chosen.up),
        link_bits_per_second: sanitize_nonneg(chosen.row.link_bits_per_second),
        adapter_name,
        adapter_description: chosen.row.description.clone(),
        interfaces: rows
            .iter()
            .map(|row| NetworkInterfaceInfo {
                alias: row.alias.clone(),
                description: row.description.clone(),
                link_bits_per_second: sanitize_nonneg(row.link_bits_per_second),
                is_physical: row.is_physical,
            })
            .collect(),
    }
}

fn build_network_from_sysinfo(
    deltas: &[(String, u64, u64)],
    dt: f64,
    allow_rate: bool,
) -> NetworkMetrics {
    if deltas.is_empty() {
        return NetworkMetrics::default();
    }
    let mut best = 0usize;
    let mut best_total = 0u64;
    for (index, (_, rx, tx)) in deltas.iter().enumerate() {
        let total = rx.saturating_add(*tx);
        if index == 0 || total > best_total {
            best = index;
            best_total = total;
        }
    }
    let (alias, rx, tx) = &deltas[best];
    let (down, up) = if allow_rate && dt > 0.0 && dt.is_finite() {
        (
            sanitize_nonneg(*rx as f64 / dt),
            sanitize_nonneg(*tx as f64 / dt),
        )
    } else {
        (0.0, 0.0)
    };
    let mut interfaces: Vec<NetworkInterfaceInfo> = deltas
        .iter()
        .map(|(alias, _, _)| NetworkInterfaceInfo {
            alias: alias.clone(),
            description: String::new(),
            link_bits_per_second: 0.0,
            is_physical: !is_virtual(alias),
        })
        .collect();
    interfaces.sort_by_key(|interface| interface.alias.to_lowercase());
    NetworkMetrics {
        down_bytes_per_second: down,
        up_bytes_per_second: up,
        link_bits_per_second: 0.0,
        adapter_name: alias.clone(),
        adapter_description: String::new(),
        interfaces,
    }
}

fn now_epoch_ms() -> f64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_millis() as f64)
        .unwrap_or(0.0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sanitize_handles_non_finite_and_clamps() {
        assert_eq!(sanitize_nonneg(f64::NAN), 0.0);
        assert_eq!(sanitize_nonneg(f64::INFINITY), 0.0);
        assert_eq!(sanitize_nonneg(f64::NEG_INFINITY), 0.0);
        assert_eq!(sanitize_nonneg(-5.0), 0.0);
        assert_eq!(sanitize_nonneg(12.5), 12.5);
        assert_eq!(clamp_percent(f64::NAN), 0.0);
        assert_eq!(clamp_percent(-1.0), 0.0);
        assert_eq!(clamp_percent(150.0), 100.0);
        assert_eq!(clamp_percent(42.0), 42.0);
    }

    #[test]
    fn ring_keeps_last_1200_samples_and_filters_by_cutoff() {
        let mut ring = SeriesRing::default();
        for index in 0..1500 {
            ring.push(index as f64 * 1000.0, index as f64);
        }
        assert_eq!(ring.points.len(), MAX_HISTORY);
        assert_eq!(ring.points.front().unwrap().t, 300_000.0);
        assert_eq!(ring.points.back().unwrap().t, 1_499_000.0);
        let filtered = ring.since(1_499_000.0 - 3.0 * 1000.0);
        assert_eq!(filtered.len(), 4);
        assert_eq!(filtered.first().unwrap().t, 1_496_000.0);
        assert_eq!(filtered.last().unwrap().t, 1_499_000.0);
        assert!(ring.since(2_000_000.0).is_empty());
    }

    #[test]
    fn history_zero_is_empty_and_positive_window_matches_latest_sample() {
        let mut engine = SensorEngine::new();
        let empty = engine.history(0);
        assert!(empty.cpu.is_empty());
        assert!(empty.gpu_usage.is_empty());
        assert!(empty.gpu_temp.is_empty());
        assert!(empty.gpu_vram.is_empty());
        assert!(empty.gpu_power.is_empty());
        assert!(empty.ram.is_empty());
        assert!(empty.disk_read.is_empty());
        assert!(empty.disk_write.is_empty());
        assert!(empty.net_down.is_empty());
        assert!(empty.net_up.is_empty());

        let first = engine.last_snapshot().expect("new() campiona subito");
        assert!(first.captured_utc.ends_with('Z'));
        let history = engine.history(60);
        assert_eq!(history.cpu.last().unwrap().v, first.cpu.usage_percent);
        assert_eq!(history.ram.last().unwrap().v, first.ram.usage_percent);
        assert_eq!(
            history.net_down.last().unwrap().v,
            first.network.down_bytes_per_second
        );

        let second = engine.sample();
        let history = engine.history(60);
        assert!(history.cpu.len() >= 2);
        assert_eq!(history.cpu.last().unwrap().v, second.cpu.usage_percent);
        assert_eq!(
            history.gpu_usage.last().unwrap().v,
            second.gpu.usage_percent
        );
    }

    #[test]
    fn smbios_parser_prefers_configured_clock_and_formats_range() {
        let mut one = vec![0u8; 0x22];
        one[0] = 17;
        one[1] = 0x22;
        one[0x15..0x17].copy_from_slice(&4800u16.to_le_bytes());
        one[0x20..0x22].copy_from_slice(&6000u16.to_le_bytes());
        one.extend_from_slice(&[0, 0]);
        assert_eq!(memory_speed_text_from_table(&one), "6000 MT/s");

        let mut rated = vec![0u8; 0x17];
        rated[0] = 17;
        rated[1] = 0x17;
        rated[0x15..0x17].copy_from_slice(&3200u16.to_le_bytes());
        rated.extend_from_slice(&[0, 0]);
        assert_eq!(memory_speed_text_from_table(&rated), "3200 MT/s");

        let mut two = Vec::new();
        for speed in [4800u16, 6000u16] {
            let mut module = vec![0u8; 0x17];
            module[0] = 17;
            module[1] = 0x17;
            module[0x15..0x17].copy_from_slice(&speed.to_le_bytes());
            module.extend_from_slice(&[0, 0]);
            two.extend_from_slice(&module);
        }
        assert_eq!(memory_speed_text_from_table(&two), "4800\u{2013}6000 MT/s");
        assert_eq!(memory_speed_text_from_table(&[]), "");
        assert_eq!(memory_speed_text(&[]), "");
    }

    #[test]
    fn mib_if_row2_layout_matches_windows_x64() {
        assert_eq!(std::mem::size_of::<MibIfRow2>(), 1352);
        assert_eq!(std::mem::offset_of!(MibIfTable2, table), 8);
        assert_eq!(std::mem::offset_of!(MibIfRow2, alias), 28);
        assert_eq!(std::mem::offset_of!(MibIfRow2, oper_status), 1156);
        assert_eq!(std::mem::offset_of!(MibIfRow2, receive_link_speed), 1200);
        assert_eq!(std::mem::offset_of!(MibIfRow2, out_octets), 1280);
    }

    #[test]
    fn network_helpers_classify_interfaces() {
        assert!(is_virtual("Hyper-V Virtual Ethernet Adapter"));
        assert!(is_virtual("Tailscale Tunnel"));
        assert!(is_virtual("TAP-Windows Adapter V9"));
        assert!(!is_virtual("Intel(R) Wi-Fi 6 AX201 160MHz"));
        assert!(is_filter_driver("WFP Lightweight Filter"));
        assert!(is_filter_driver("QoS Packet Scheduler"));
        assert!(!is_filter_driver("Realtek PCIe GbE Family Controller"));
    }

    #[test]
    fn cpu_power_uses_package_and_falls_back_to_cores() {
        let items = |rows: &[(&str, f64)]| -> Vec<(String, f64)> {
            rows.iter().map(|(name, mw)| (name.to_string(), *mw)).collect()
        };
        // Istanze reali del misuratore di energia (mW): il package vince sui core.
        let full = items(&[
            ("RAPL_Package0_PKG", 47085.15),
            ("RAPL_Package0_Core0_CORE", 1198.41),
            ("RAPL_Package0_Core1_CORE", 111.23),
            ("_Total", 0.0),
        ]);
        let watts = cpu_power_watts(&full).expect("package presente");
        assert!((watts - 47.08515).abs() < 1e-6);
        // Senza package si sommano i core.
        let cores = items(&[("RAPL_Package0_Core0_CORE", 1500.0), ("RAPL_Package0_Core1_CORE", 2500.0)]);
        assert_eq!(cpu_power_watts(&cores), Some(4.0));
        // Nessuna istanza utile (o solo _Total): non disponibile.
        assert_eq!(cpu_power_watts(&items(&[("_Total", 0.0)])), None);
        assert_eq!(cpu_power_watts(&items(&[("RAPL_Package0_PKG", -5.0)])), None);
        assert_eq!(cpu_power_watts(&[]), None);
    }

    #[test]
    fn disk_temperature_parses_descriptor_and_rejects_invalid() {
        let mut buffer = [0u8; 40];
        buffer[12..14].copy_from_slice(&1u16.to_le_bytes()); // InfoCount
        buffer[26..28].copy_from_slice(&47i16.to_le_bytes()); // TemperatureInfo[0].Temperature
        assert_eq!(parse_disk_temperature(&buffer, 40), Some(47.0));
        // Descriptor troncato o InfoCount zero: nessuna lettura.
        assert_eq!(parse_disk_temperature(&buffer, 39), None);
        buffer[12..14].copy_from_slice(&0u16.to_le_bytes());
        assert_eq!(parse_disk_temperature(&buffer, 40), None);
        // Sentinella "non riportato" (0x8000) e valori fuori scala: scartati.
        buffer[12..14].copy_from_slice(&1u16.to_le_bytes());
        buffer[26..28].copy_from_slice(&i16::MIN.to_le_bytes());
        assert_eq!(parse_disk_temperature(&buffer, 40), None);
        buffer[26..28].copy_from_slice(&130i16.to_le_bytes());
        assert_eq!(parse_disk_temperature(&buffer, 40), None);
    }
}
