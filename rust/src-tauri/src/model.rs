//! Modello dati della riscrittura: configurazione widget (schema 2), preset e
//! normalizzazione fail-safe. I nomi JSON restano compatibili con la versione C#
//! per facilitare l'import dei widget esistenti.

use serde::{Deserialize, Serialize};
use std::collections::HashMap;

pub const CURRENT_SCHEMA: u32 = 2;
pub const DEFAULT_WIDTH: f64 = 360.0;
pub const DEFAULT_HEIGHT: f64 = 170.0;
pub const MIN_WIDTH: f64 = 140.0;
pub const MIN_HEIGHT: f64 = 70.0;

pub const ELEMENT_KEYS: [&str; 7] = ["net", "cpu", "gpu", "ram", "disk", "ai", "ds"];
pub const PROVIDER_KEYS: [&str; 3] = ["deepseek", "openai", "anthropic"];
pub const COLOR_KEYS: [&str; 6] = ["cpu", "gpu", "ram", "disk", "net", "ds"];
pub const GRAPH_SECONDS_OPTIONS: [u32; 6] = [30, 60, 120, 180, 300, 600];
pub const INTERVAL_OPTIONS: [f64; 3] = [0.5, 1.0, 2.0];
pub const DEFAULT_ROW_ORDER: [&str; 7] = ["net", "cpu", "gpu", "ram", "disk", "ai", "ds"];
pub const DEFAULT_PANEL_ORDER: [&str; 7] = ["cpu", "gpu", "ram", "disk", "net", "ai", "ds"];

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum WidgetLayout {
    Rows,
    Cards,
    Tiles,
    Panel,
    PanelGraph,
}

impl Default for WidgetLayout {
    fn default() -> Self {
        Self::Rows
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum GraphStyle {
    Area,
    Line,
    Bars,
    Step,
}

impl Default for GraphStyle {
    fn default() -> Self {
        Self::Area
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum AppTheme {
    System,
    Dark,
    Light,
}

impl Default for AppTheme {
    fn default() -> Self {
        Self::System
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum BackdropKind {
    Blur,
    Mica,
    MicaAlt,
    Acrylic,
    None,
}

impl Default for BackdropKind {
    fn default() -> Self {
        Self::Blur
    }
}

fn default_panel_opacity() -> f64 {
    0.45
}

fn default_scale() -> f64 {
    1.0
}

fn default_graph_seconds() -> u32 {
    60
}

fn default_interval() -> f64 {
    1.0
}

fn default_providers() -> Vec<String> {
    PROVIDER_KEYS.iter().map(|s| s.to_string()).collect()
}

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WidgetConfig {
    pub schema: u32,
    pub id: String,
    pub name: String,

    pub has_position: bool,
    pub monitor: Option<String>,
    pub offset_x: f64,
    pub offset_y: f64,
    pub width: f64,
    pub height: f64,

    pub show_network: bool,
    pub show_cpu: bool,
    pub show_gpu: bool,
    pub show_ram: bool,
    pub show_disk: bool,
    pub show_ai: bool,
    #[serde(rename = "showDeepSeek")]
    pub show_deepseek: bool,
    pub show_secondary: bool,
    pub show_title: bool,

    pub ai_providers: Vec<String>,
    pub ai_budgets: HashMap<String, f64>,
    pub order: Vec<String>,

    pub layout: WidgetLayout,
    pub graph_style: GraphStyle,
    pub theme: AppTheme,
    pub backdrop: BackdropKind,
    pub panel_opacity: f64,
    pub text_scale: f64,
    pub row_scale: f64,
    pub ui_scale: f64,
    /// Raggio angoli del widget in px (0..=40); `None` = come l'impostazione globale.
    #[serde(default)]
    pub corner_radius: Option<f64>,

    pub colors: HashMap<String, String>,
    pub graph_width_scale: f64,
    pub graph_height_scale: f64,
    pub graph_seconds: u32,
    pub interval_seconds: f64,

    pub topmost: bool,
    pub keep_on_desktop: bool,
    pub locked: bool,
    pub click_through: bool,
    pub closed: bool,
    pub software_render: bool,
}

impl Default for WidgetConfig {
    fn default() -> Self {
        Self {
            schema: CURRENT_SCHEMA,
            id: "main".into(),
            name: String::new(),
            has_position: false,
            monitor: None,
            offset_x: 0.0,
            offset_y: 0.0,
            width: DEFAULT_WIDTH,
            height: DEFAULT_HEIGHT,
            show_network: true,
            show_cpu: true,
            show_gpu: true,
            show_ram: true,
            show_disk: true,
            show_ai: false,
            show_deepseek: false,
            show_secondary: true,
            show_title: false,
            ai_providers: default_providers(),
            ai_budgets: HashMap::new(),
            order: Vec::new(),
            layout: WidgetLayout::Rows,
            graph_style: GraphStyle::Area,
            theme: AppTheme::System,
            backdrop: BackdropKind::Blur,
            panel_opacity: default_panel_opacity(),
            text_scale: default_scale(),
            row_scale: default_scale(),
            ui_scale: default_scale(),
            corner_radius: None,
            colors: HashMap::new(),
            graph_width_scale: default_scale(),
            graph_height_scale: default_scale(),
            graph_seconds: default_graph_seconds(),
            interval_seconds: default_interval(),
            topmost: true,
            keep_on_desktop: false,
            locked: false,
            click_through: false,
            closed: false,
            software_render: true,
        }
    }
}

impl WidgetConfig {
    pub fn is_panel_layout(&self) -> bool {
        matches!(self.layout, WidgetLayout::Panel | WidgetLayout::PanelGraph)
    }

    pub fn is_element_visible(&self, key: &str) -> bool {
        match key {
            "net" => self.show_network,
            "cpu" => self.show_cpu,
            "gpu" => self.show_gpu,
            "ram" => self.show_ram,
            "disk" => self.show_disk,
            "ai" => self.show_ai,
            "ds" => self.show_deepseek,
            _ => false,
        }
    }

    pub fn set_element_visible(&mut self, key: &str, on: bool) {
        match key {
            "net" => self.show_network = on,
            "cpu" => self.show_cpu = on,
            "gpu" => self.show_gpu = on,
            "ram" => self.show_ram = on,
            "disk" => self.show_disk = on,
            "ai" => self.show_ai = on,
            "ds" => self.show_deepseek = on,
            _ => {}
        }
    }

    /// Elementi visibili nell'ordine scelto; i nuovi elementi non ordinati vanno in coda.
    pub fn elements(&self) -> Vec<&'static str> {
        let visible: Vec<&'static str> = ELEMENT_KEYS
            .iter()
            .copied()
            .filter(|k| self.is_element_visible(k))
            .collect();
        let basis: Vec<&str> = if self.order.is_empty() {
            if self.is_panel_layout() {
                DEFAULT_PANEL_ORDER.to_vec()
            } else {
                DEFAULT_ROW_ORDER.to_vec()
            }
        } else {
            self.order.iter().map(String::as_str).collect()
        };
        let mut ordered: Vec<&'static str> = Vec::with_capacity(visible.len());
        for key in basis {
            if let Some(found) = visible.iter().copied().find(|k| *k == key) {
                if !ordered.contains(&found) {
                    ordered.push(found);
                }
            }
        }
        for key in visible {
            if !ordered.contains(&key) {
                ordered.push(key);
            }
        }
        ordered
    }

    #[allow(dead_code)]
    pub fn move_element(&mut self, key: &str, delta: i32) {
        let mut order: Vec<String> = self.elements().iter().map(|s| s.to_string()).collect();
        let Some(i) = order.iter().position(|k| k == key) else {
            return;
        };
        let j = i as i32 + delta;
        if j < 0 || j as usize >= order.len() {
            return;
        }
        order.swap(i, j as usize);
        self.order = order;
    }

    pub fn display_name(&self) -> String {
        let chosen = self.name.trim();
        if !chosen.is_empty() {
            return chosen.to_string();
        }
        let visible = self.elements();
        if visible.is_empty() {
            return "VUOTO".into();
        }
        if self.show_network
            && self.show_cpu
            && self.show_gpu
            && self.show_ram
            && self.show_disk
            && !self.show_ai
            && !self.show_deepseek
        {
            return "TUTTO".into();
        }
        let labels: [(&str, &str); 7] = [
            ("cpu", "CPU"),
            ("gpu", "GPU"),
            ("ram", "RAM"),
            ("disk", "DISCO"),
            ("net", "RETE"),
            ("ai", "AI"),
            ("ds", "DEEPSEEK"),
        ];
        labels
            .iter()
            .filter(|(k, _)| visible.contains(k))
            .map(|(_, label)| *label)
            .collect::<Vec<_>>()
            .join("+")
    }

    #[allow(dead_code)]
    pub fn color_of(&self, element: &str) -> Option<&str> {
        self.colors
            .get(element)
            .map(String::as_str)
            .filter(|v| *v != "auto")
    }

    /// Normalizza sul posto: input manuale, JSON corrotto o versioni future non
    /// devono produrre finestre inutilizzabili o valori fuori scala.
    pub fn sanitized(mut self) -> Self {
        self.schema = CURRENT_SCHEMA;
        if !is_valid_widget_id(&self.id) {
            self.id = "main".into();
        }
        self.name = clean_text(&self.name, 64);
        self.monitor = self
            .monitor
            .as_deref()
            .map(|m| clean_text(m, 64))
            .filter(|m| !m.is_empty());

        self.width = finite(self.width, DEFAULT_WIDTH, MIN_WIDTH, 4000.0);
        self.height = finite(self.height, DEFAULT_HEIGHT, MIN_HEIGHT, 2000.0);
        self.offset_x = finite(self.offset_x, 0.0, -100_000.0, 100_000.0);
        self.offset_y = finite(self.offset_y, 0.0, -100_000.0, 100_000.0);

        self.panel_opacity = finite(self.panel_opacity, 0.45, 0.0, 1.0);
        self.text_scale = finite(self.text_scale, 1.0, 0.6, 2.2);
        self.row_scale = finite(self.row_scale, 1.0, 0.6, 3.0);
        self.ui_scale = finite(self.ui_scale, 1.0, 0.5, 2.5);
        self.corner_radius = self.corner_radius.and_then(|v| {
            if v.is_finite() {
                Some(v.round().clamp(0.0, crate::corners::MAX_RADIUS))
            } else {
                None
            }
        });
        self.graph_width_scale = finite(self.graph_width_scale, 1.0, 0.3, 4.0);
        self.graph_height_scale = finite(self.graph_height_scale, 1.0, 0.4, 3.0);
        if !GRAPH_SECONDS_OPTIONS.contains(&self.graph_seconds) {
            self.graph_seconds = default_graph_seconds();
        }
        if !INTERVAL_OPTIONS.contains(&self.interval_seconds) {
            self.interval_seconds = default_interval();
        }

        self.colors
            .retain(|k, v| COLOR_KEYS.contains(&k.as_str()) && is_valid_color(v));
        self.order.retain(|k| ELEMENT_KEYS.contains(&k.as_str()));
        let mut seen = std::collections::HashSet::new();
        self.order.retain(|k| seen.insert(k.clone()));

        self.ai_providers.retain(|p| PROVIDER_KEYS.contains(&p.as_str()));
        let mut seen = std::collections::HashSet::new();
        self.ai_providers.retain(|p| seen.insert(p.clone()));

        self.ai_budgets
            .retain(|k, v| PROVIDER_KEYS.contains(&k.as_str()) && v.is_finite() && *v >= 0.0 && *v <= 1_000_000.0);

        if !ELEMENT_KEYS.iter().any(|k| self.is_element_visible(k)) {
            self.show_cpu = true;
        }
        self
    }
}

pub fn is_valid_widget_id(id: &str) -> bool {
    !id.is_empty()
        && id.len() <= 32
        && id
            .chars()
            .all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || c == '-' || c == '_')
}

pub fn is_valid_color(v: &str) -> bool {
    v == "auto"
        || (v.len() == 7
            && v.starts_with('#')
            && v[1..].chars().all(|c| c.is_ascii_hexdigit()))
}

fn finite(value: f64, fallback: f64, min: f64, max: f64) -> f64 {
    if value.is_finite() {
        value.clamp(min, max)
    } else {
        fallback
    }
}

pub fn clean_text(value: &str, max_chars: usize) -> String {
    value
        .chars()
        .filter(|c| !c.is_control())
        .take(max_chars)
        .collect::<String>()
        .trim()
        .to_string()
}

#[derive(Clone, Copy, Debug, Serialize)]
pub struct WidgetPreset {
    pub key: Option<&'static str>,
    pub label: &'static str,
    pub glyph: &'static str,
    pub description: &'static str,
    pub layout: WidgetLayout,
    pub elements: &'static [&'static str],
}

/// Unica fonte per menu, tray e Hub: i preset non possono divergere.
pub const PRESETS: [WidgetPreset; 8] = [
    WidgetPreset {
        key: None,
        label: "TUTTO",
        glyph: "\u{E7F4}",
        description: "CPU, GPU, RAM, disco e rete in un unico pannello.",
        layout: WidgetLayout::Rows,
        elements: &["net", "cpu", "gpu", "ram", "disk"],
    },
    WidgetPreset {
        key: Some("cpu"),
        label: "CPU",
        glyph: "\u{E950}",
        description: "Utilizzo e frequenza della CPU.",
        layout: WidgetLayout::Tiles,
        elements: &["cpu"],
    },
    WidgetPreset {
        key: Some("gpu"),
        label: "GPU",
        glyph: "\u{E7FC}",
        description: "Utilizzo, temperatura e VRAM della scheda video.",
        layout: WidgetLayout::Tiles,
        elements: &["gpu"],
    },
    WidgetPreset {
        key: Some("ram"),
        label: "RAM",
        glyph: "\u{E964}",
        description: "Memoria utilizzata e frequenza.",
        layout: WidgetLayout::Tiles,
        elements: &["ram"],
    },
    WidgetPreset {
        key: Some("net"),
        label: "RETE",
        glyph: "\u{E968}",
        description: "Upload e download dell'adattatore attivo.",
        layout: WidgetLayout::Rows,
        elements: &["net"],
    },
    WidgetPreset {
        key: Some("cpugpu"),
        label: "CPU+GPU",
        glyph: "\u{E9D9}",
        description: "Due schede con i dati principali.",
        layout: WidgetLayout::Cards,
        elements: &["cpu", "gpu"],
    },
    WidgetPreset {
        key: Some("ai"),
        label: "AI",
        glyph: "\u{E945}",
        description: "Budget rimasto, budget consumato e token totali di DeepSeek, ChatGPT e Claude (solo numeri).",
        layout: WidgetLayout::PanelGraph,
        elements: &["ai"],
    },
    WidgetPreset {
        key: Some("ds"),
        label: "DEEPSEEK",
        glyph: "\u{E9D2}",
        description: "Saldo, spesa di oggi e del mese, token e cache hit per modello, con grafico giornaliero.",
        layout: WidgetLayout::PanelGraph,
        elements: &["ds"],
    },
];

impl WidgetPreset {
    pub fn key_str(&self) -> &'static str {
        self.key.unwrap_or("tutto")
    }
}

pub fn find_preset(key: &str) -> Option<&'static WidgetPreset> {
    PRESETS
        .iter()
        .find(|p| p.key_str() == key || p.label.eq_ignore_ascii_case(key))
}

pub fn config_for_preset(preset: &WidgetPreset, id: &str) -> WidgetConfig {
    let mut c = WidgetConfig {
        id: id.to_string(),
        ..Default::default()
    };
    c.layout = preset.layout;
    c.name = preset.label.to_string();
    for key in ELEMENT_KEYS {
        c.set_element_visible(key, preset.elements.contains(&key));
    }
    if matches!(preset.key, Some("ai") | Some("ds")) {
        c.show_title = false;
        c.panel_opacity = 0.45;
    }
    // Dimensioni iniziali comode per il layout scelto.
    c.width = match preset.layout {
        WidgetLayout::Tiles => 360.0,
        WidgetLayout::Cards => 360.0,
        WidgetLayout::Rows => 360.0,
        WidgetLayout::Panel | WidgetLayout::PanelGraph => 360.0,
    };
    // Altezze iniziali calibrate sul numero di elementi; il widget può comunque
    // crescere/adattarsi con "Adatta altezza" quando il contenuto lo richiede.
    let n = c.elements().len().max(1);
    c.height = match preset.layout {
        WidgetLayout::Rows => (n as f64 * 30.0 + 22.0).max(MIN_HEIGHT),
        WidgetLayout::Tiles => {
            let rows = (n + 1) / 2;
            (rows as f64 * 150.0 + 20.0).max(140.0)
        }
        WidgetLayout::Cards => match n {
            1 => 170.0,
            2 => 300.0,
            _ => (n as f64 * 140.0).max(300.0),
        },
        WidgetLayout::Panel | WidgetLayout::PanelGraph => 480.0,
    };
    c.sanitized()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn preset_count_and_defaults() {
        assert_eq!(PRESETS.len(), 8);
        let c = config_for_preset(find_preset("cpugpu").unwrap(), "cpugpu-1");
        assert_eq!(c.layout, WidgetLayout::Cards);
        assert_eq!(c.elements(), vec!["cpu", "gpu"]);
        assert_eq!(c.display_name(), "CPU+GPU");
    }

    #[test]
    fn sanitize_clamps_and_repairs() {
        let mut c = WidgetConfig {
            id: "../evil".into(),
            width: f64::NAN,
            height: -10.0,
            panel_opacity: 9.0,
            graph_seconds: 999,
            interval_seconds: 0.7,
            show_network: false,
            show_cpu: false,
            show_gpu: false,
            show_ram: false,
            show_disk: false,
            order: vec!["x".into(), "ram".into(), "ram".into(), "cpu".into()],
            colors: [("cpu".into(), "red".into()), ("gpu".into(), "#FFB84D".into())]
                .into_iter()
                .collect(),
            ..Default::default()
        };
        c.ai_budgets.insert("deepseek".into(), -3.0);
        c.ai_budgets.insert("openai".into(), 25.0);
        let c = c.sanitized();
        assert_eq!(c.id, "main");
        assert_eq!(c.width, DEFAULT_WIDTH);
        assert_eq!(c.height, MIN_HEIGHT);
        assert_eq!(c.panel_opacity, 1.0);
        assert_eq!(c.graph_seconds, 60);
        assert_eq!(c.interval_seconds, 1.0);
        assert!(c.show_cpu);
        assert_eq!(c.order, vec!["ram", "cpu"]);
        assert_eq!(c.colors.len(), 1);
        assert_eq!(c.ai_budgets.get("openai"), Some(&25.0));
        assert!(!c.ai_budgets.contains_key("deepseek"));
    }

    #[test]
    fn element_order_and_moves() {
        let mut c = WidgetConfig::default();
        assert_eq!(c.elements(), vec!["net", "cpu", "gpu", "ram", "disk"]);
        c.move_element("cpu", -1);
        assert_eq!(c.order, vec!["cpu", "net", "gpu", "ram", "disk"]);
        c.move_element("gpu", -1);
        assert_eq!(c.elements(), vec!["cpu", "gpu", "net", "ram", "disk"]);
        c.set_element_visible("net", false);
        c.set_element_visible("disk", false);
        assert_eq!(c.elements(), vec!["cpu", "gpu", "ram"]);
    }

    #[test]
    fn json_roundtrip_is_camel_case() {
        let c = WidgetConfig::default();
        let text = serde_json::to_string(&c).unwrap();
        assert!(text.contains("\"showNetwork\":true"));
        assert!(text.contains("\"showDeepSeek\":false"));
        assert!(text.contains("\"cornerRadius\":null"));
        assert!(text.contains("\"graphSeconds\":60"));
        assert!(text.contains("\"layout\":\"rows\""));
        let back: WidgetConfig = serde_json::from_str(&text).unwrap();
        assert_eq!(back.elements(), c.elements());
    }

    #[test]
    fn corner_radius_override_is_optional_and_clamped() {
        // Vecchie config senza campo: nessun override (segue il globale).
        let old: WidgetConfig = serde_json::from_str(r#"{"id":"w1","layout":"rows"}"#).unwrap();
        assert_eq!(old.corner_radius, None);
        let with: WidgetConfig = serde_json::from_str(r#"{"id":"w1","layout":"rows","cornerRadius":12.6}"#).unwrap();
        assert_eq!(with.clone().sanitized().corner_radius, Some(13.0));
        let c = WidgetConfig { corner_radius: Some(999.0), ..Default::default() }.sanitized();
        assert_eq!(c.corner_radius, Some(crate::corners::MAX_RADIUS));
        let c = WidgetConfig { corner_radius: Some(-3.0), ..Default::default() }.sanitized();
        assert_eq!(c.corner_radius, Some(0.0));
        let c = WidgetConfig { corner_radius: Some(f64::NAN), ..Default::default() }.sanitized();
        assert_eq!(c.corner_radius, None);
    }

    #[test]
    fn invalid_enum_wire_value_fails_to_default() {
        let partial = r#"{"id":"w1","layout":"unknown"}"#;
        let parsed: Result<WidgetConfig, _> = serde_json::from_str(partial);
        assert!(parsed.is_err());
    }
}
