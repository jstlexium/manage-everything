// Page Son (port de Audio/AudioService.cs, CoreAudioInterop.cs, SoundViewModel / AppChannel).
// Sortie par défaut, volume général, mélangeur par application (toutes les sorties actives), vu-mètres.
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet};
use std::sync::Mutex;
use windows::core::{Interface, GUID, HSTRING, PCWSTR, PWSTR};
use windows::Win32::Devices::FunctionDiscovery::PKEY_Device_FriendlyName;
use windows::Win32::Foundation::S_OK;
use windows::Win32::Media::Audio::Endpoints::{IAudioEndpointVolume, IAudioMeterInformation};
use windows::Win32::Media::Audio::*;
use windows::Win32::System::Com::{CoCreateInstance, CoInitializeEx, CoTaskMemFree, CLSCTX_ALL, COINIT_MULTITHREADED, STGM_READ};

// IPolicyConfig : interface non documentée de Windows (Vista → 11), utilisée par EarTrumpet et le panneau Son
// pour changer le périphérique par défaut. Seule SetDefaultEndpoint est appelée ; les autres réservent leur place.
#[allow(non_snake_case)]
mod policy {
    use std::ffi::c_void;
    use windows::core::{interface, HRESULT, IUnknown, IUnknown_Vtbl, PCWSTR};
    use windows::Win32::Media::Audio::ERole;
    #[interface("F8679F50-850A-41CF-9C72-430F290290C8")]
    pub unsafe trait IPolicyConfig: IUnknown {
        fn GetMixFormat(&self, a: PCWSTR, b: *mut c_void) -> HRESULT;
        fn GetDeviceFormat(&self, a: PCWSTR, b: i32, c: *mut c_void) -> HRESULT;
        fn ResetDeviceFormat(&self, a: PCWSTR) -> HRESULT;
        fn SetDeviceFormat(&self, a: PCWSTR, b: *mut c_void, c: *mut c_void) -> HRESULT;
        fn GetProcessingPeriod(&self, a: PCWSTR, b: i32, c: *mut c_void, d: *mut c_void) -> HRESULT;
        fn SetProcessingPeriod(&self, a: PCWSTR, b: *mut c_void) -> HRESULT;
        fn GetShareMode(&self, a: PCWSTR, b: *mut c_void) -> HRESULT;
        fn SetShareMode(&self, a: PCWSTR, b: *mut c_void) -> HRESULT;
        fn GetPropertyValue(&self, a: PCWSTR, b: *mut c_void, c: *mut c_void) -> HRESULT;
        fn SetPropertyValue(&self, a: PCWSTR, b: *mut c_void, c: *mut c_void) -> HRESULT;
        fn SetDefaultEndpoint(&self, id: PCWSTR, role: ERole) -> HRESULT;
        fn SetEndpointVisibility(&self, a: PCWSTR, b: i32) -> HRESULT;
    }
    // Les méthodes générées restent privées au module.
    pub unsafe fn set_default_endpoint(p: &IPolicyConfig, id: PCWSTR, role: ERole) -> HRESULT {
        unsafe { p.SetDefaultEndpoint(id, role) }
    }
}
use policy::IPolicyConfig;
const POLICY_CONFIG: GUID = GUID::from_u128(0x870AF99C_171D_4F9E_AF0D_E63DF40C2BC9);

struct Session {
    volume: ISimpleAudioVolume,
    meter: IAudioMeterInformation,
    key: String,
    name: String,
    exe: Option<String>,
}

struct Audio {
    enumerator: IMMDeviceEnumerator,
    managers: HashMap<String, IAudioSessionManager2>,
    sessions: HashMap<String, Session>,
    master: Option<(String, IAudioEndpointVolume, IAudioMeterInformation)>,
}
// Objets COM de l'appartement multithread : utilisables depuis n'importe quel fil, un à la fois (Mutex).
unsafe impl Send for Audio {}

static AUDIO: Mutex<Option<Audio>> = Mutex::new(None);

fn take(p: PWSTR) -> String {
    let s = unsafe { p.to_string().unwrap_or_default() };
    unsafe { CoTaskMemFree(Some(p.0 as _)) };
    s
}

fn with<R>(f: impl FnOnce(&mut Audio) -> windows::core::Result<R>) -> Result<R, String> {
    unsafe { _ = CoInitializeEx(None, COINIT_MULTITHREADED) };
    let mut g = AUDIO.lock().unwrap();
    if g.is_none() {
        let enumerator = unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL) }.map_err(|e| e.message())?;
        *g = Some(Audio { enumerator, managers: HashMap::new(), sessions: HashMap::new(), master: None });
    }
    f(g.as_mut().unwrap()).map_err(|e| e.message())
}

fn friendly_name(d: &IMMDevice) -> String {
    unsafe { d.OpenPropertyStore(STGM_READ).and_then(|s| s.GetValue(&PKEY_Device_FriendlyName)) }
        .map(|v| v.to_string())
        .ok()
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| "Sortie audio".into())
}

fn outputs(a: &Audio) -> windows::core::Result<Vec<(String, String)>> {
    unsafe {
        let c = a.enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE)?;
        (0..c.GetCount()?).map(|i| { let d = c.Item(i)?; Ok((take(d.GetId()?), friendly_name(&d))) }).collect()
    }
}

fn default_id(a: &Audio) -> Option<String> {
    unsafe { a.enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia).and_then(|d| d.GetId()).ok().map(take) }
}

fn name_of(c: &IAudioSessionControl2, pid: u32, system: bool, exe: Option<&str>) -> String {
    if system {
        return "Sons système".into();
    }
    // Un nom « @dll,-123 » est une référence de ressource, pas un nom lisible.
    if let Some(n) = unsafe { c.GetDisplayName() }.ok().map(take).filter(|n| !n.trim().is_empty() && !n.starts_with('@')) {
        return n;
    }
    match exe {
        Some(e) => crate::apps::display_name(e),
        None => format!("Processus {pid}"),
    }
}

/// Relit sorties, sortie par défaut et sessions ; garde les objets des sessions déjà connues.
fn refresh(a: &mut Audio) -> windows::core::Result<(Vec<(String, String)>, Option<String>)> {
    let outs = outputs(a)?;
    let def = default_id(a);
    if a.master.as_ref().map(|m| &m.0) != def.as_ref() {
        a.master = None;
        if let Some(id) = &def {
            unsafe {
                let d = a.enumerator.GetDevice(&HSTRING::from(id))?;
                a.master = Some((id.clone(), d.Activate(CLSCTX_ALL, None)?, d.Activate(CLSCTX_ALL, None)?));
            }
        }
    }
    let wanted: HashSet<&String> = outs.iter().map(|o| &o.0).collect();
    a.managers.retain(|id, _| wanted.contains(id));
    for (id, _) in &outs {
        if !a.managers.contains_key(id) {
            // Sortie débranchée entre deux lectures : elle sera reprise au prochain passage.
            if let Ok(m) = unsafe { a.enumerator.GetDevice(&HSTRING::from(id)).and_then(|d| d.Activate::<IAudioSessionManager2>(CLSCTX_ALL, None)) } {
                a.managers.insert(id.clone(), m);
            }
        }
    }
    let mut seen = HashSet::new();
    for m in a.managers.values() {
        let Ok(list) = (unsafe { m.GetSessionEnumerator() }) else { continue };
        for i in 0..unsafe { list.GetCount() }.unwrap_or(0) {
            let Ok(c) = (unsafe { list.GetSession(i) }).and_then(|s| s.cast::<IAudioSessionControl2>()) else { continue };
            unsafe {
                if c.GetState().is_ok_and(|s| s == AudioSessionStateExpired) {
                    continue;
                }
                let Ok(id) = c.GetSessionInstanceIdentifier().map(take) else { continue };
                seen.insert(id.clone());
                if a.sessions.contains_key(&id) {
                    continue;
                }
                let (Ok(volume), Ok(meter)) = (c.cast::<ISimpleAudioVolume>(), c.cast::<IAudioMeterInformation>()) else { continue };
                let pid = c.GetProcessId().unwrap_or(0);
                let system = c.IsSystemSoundsSession() == S_OK;
                let exe = if system { None } else { crate::apps::query_path(pid) };
                // Clé de regroupement : un exécutable = une ligne.
                let key = if system { "system".into() } else { exe.as_ref().map(|e| e.to_lowercase()).unwrap_or(format!("pid:{pid}")) };
                let name = name_of(&c, pid, system, exe.as_deref());
                a.sessions.insert(id, Session { volume, meter, key, name, exe });
            }
        }
    }
    a.sessions.retain(|id, _| seen.contains(id));
    Ok((outs, def))
}

pub fn state() -> Result<Value, String> {
    with(|a| {
        let (outs, def) = refresh(a)?;
        let master = a.master.as_ref().map(|(_, v, _)| unsafe { json!({ "volume": (v.GetMasterVolumeLevelScalar().unwrap_or(0.0) * 100.0).round(), "muted": v.GetMute().is_ok_and(|m| m.as_bool()) }) });
        // Lecture : la première session de chaque app fait foi.
        let mut apps: Vec<Value> = vec![];
        let mut done = HashSet::new();
        for s in a.sessions.values() {
            if !done.insert(&s.key) {
                continue;
            }
            unsafe {
                apps.push(json!({ "key": s.key, "name": s.name, "exe": s.exe,
                    "volume": (s.volume.GetMasterVolume().unwrap_or(0.0) * 100.0).round(), "muted": s.volume.GetMute().is_ok_and(|m| m.as_bool()) }));
            }
        }
        Ok(json!({ "outputs": outs.iter().map(|(id, n)| json!({ "id": id, "name": n })).collect::<Vec<_>>(), "default": def, "master": master, "apps": apps }))
    })
}

/// Niveaux crête (0–1) : général et par app (le plus fort de ses sessions).
pub fn peaks() -> Result<Value, String> {
    with(|a| {
        let master = a.master.as_ref().map(|(_, _, m)| unsafe { m.GetPeakValue().unwrap_or(0.0) }).unwrap_or(0.0);
        let mut apps: HashMap<&str, f32> = HashMap::new();
        for s in a.sessions.values() {
            let p = unsafe { s.meter.GetPeakValue() }.unwrap_or(0.0);
            let e = apps.entry(&s.key).or_default();
            *e = e.max(p);
        }
        Ok(json!({ "master": master, "apps": apps }))
    })
}

/// Volume (0–100) ou sourdine : « master » = sortie par défaut, sinon toutes les sessions de l'app suivent.
pub fn set(key: &str, volume: Option<f64>, mute: Option<bool>) -> Result<Value, String> {
    with(|a| unsafe {
        let v = volume.map(|v| (v / 100.0).clamp(0.0, 1.0) as f32);
        if key == "master" {
            if let Some((_, ev, _)) = &a.master {
                if let Some(v) = v {
                    ev.SetMasterVolumeLevelScalar(v, &GUID::zeroed())?;
                }
                if let Some(m) = mute {
                    ev.SetMute(m, &GUID::zeroed())?;
                }
            }
        } else {
            for s in a.sessions.values().filter(|s| s.key == key) {
                if let Some(v) = v {
                    _ = s.volume.SetMasterVolume(v, &GUID::zeroed());
                }
                if let Some(m) = mute {
                    _ = s.volume.SetMute(m, &GUID::zeroed());
                }
            }
        }
        Ok(json!(true))
    })
}

/// Fait de cette sortie la sortie par défaut, pour les trois rôles Windows.
pub fn set_default(id: &str) -> Result<Value, String> {
    with(|a| unsafe {
        if !outputs(a)?.iter().any(|o| o.0 == id) {
            return Ok(json!(false));
        }
        let p: IPolicyConfig = CoCreateInstance(&POLICY_CONFIG, None, CLSCTX_ALL)?;
        let id = HSTRING::from(id);
        for role in [eConsole, eMultimedia, eCommunications] {
            policy::set_default_endpoint(&p, PCWSTR(id.as_ptr()), role).ok()?;
        }
        Ok(json!(true))
    })
}
