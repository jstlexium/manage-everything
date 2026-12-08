// Registre : petites lectures / écritures partagées par les pages PC.
use windows::core::{HSTRING, PCWSTR, PWSTR};
use windows::Win32::System::Registry::*;

pub use windows::Win32::System::Registry::{HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE};

/// REG_DWORD (en texte), REG_SZ ou la première chaîne d'un REG_MULTI_SZ.
pub fn read(root: HKEY, key: &str, name: &str) -> Option<String> {
    let (mut ty, mut buf) = (REG_VALUE_TYPE(0), [0u16; 512]);
    let mut len = (buf.len() * 2) as u32;
    unsafe {
        RegGetValueW(root, &HSTRING::from(key), &HSTRING::from(name), RRF_RT_REG_DWORD | RRF_RT_REG_SZ | RRF_RT_REG_MULTI_SZ,
            Some(&mut ty), Some(buf.as_mut_ptr().cast()), Some(&mut len))
    }
    .ok()
    .ok()?;
    if ty == REG_DWORD {
        return Some((buf[0] as u32 | (buf[1] as u32) << 16).to_string());
    }
    let n = buf[..len as usize / 2].iter().position(|&c| c == 0).unwrap_or(len as usize / 2);
    (ty == REG_SZ || ty == REG_MULTI_SZ).then(|| String::from_utf16_lossy(&buf[..n]))
}

pub fn binary(root: HKEY, key: &str, name: &str) -> Option<Vec<u8>> {
    let mut buf = vec![0u8; 256];
    let mut len = buf.len() as u32;
    unsafe { RegGetValueW(root, &HSTRING::from(key), &HSTRING::from(name), RRF_RT_REG_BINARY, None, Some(buf.as_mut_ptr().cast()), Some(&mut len)) }
        .ok()
        .ok()?;
    buf.truncate(len as usize);
    Some(buf)
}

fn open(root: HKEY, key: &str) -> Option<HKEY> {
    let mut h = HKEY::default();
    unsafe { RegOpenKeyExW(root, &HSTRING::from(key), None, KEY_READ, &mut h) }.ok().ok()?;
    Some(h)
}

pub fn subkeys(root: HKEY, key: &str) -> Vec<String> {
    let Some(h) = open(root, key) else { return vec![] };
    let mut out = vec![];
    for i in 0.. {
        let mut buf = [0u16; 256];
        let mut len = buf.len() as u32;
        if unsafe { RegEnumKeyExW(h, i, Some(PWSTR(buf.as_mut_ptr())), &mut len, None, None, None, None) }.is_err() {
            break;
        }
        out.push(String::from_utf16_lossy(&buf[..len as usize]));
    }
    unsafe { _ = RegCloseKey(h) };
    out
}

/// Noms des valeurs d'une clé.
pub fn value_names(root: HKEY, key: &str) -> Vec<String> {
    let Some(h) = open(root, key) else { return vec![] };
    let mut out = vec![];
    for i in 0.. {
        let mut buf = [0u16; 512];
        let mut len = buf.len() as u32;
        if unsafe { RegEnumValueW(h, i, Some(PWSTR(buf.as_mut_ptr())), &mut len, None, None, None, None) }.is_err() {
            break;
        }
        out.push(String::from_utf16_lossy(&buf[..len as usize]));
    }
    unsafe { _ = RegCloseKey(h) };
    out
}

pub enum Data<'a> {
    Dword(u32),
    Sz(&'a str),
    Binary(&'a [u8]),
    Delete,
}

/// Écrit (ou supprime) une valeur ; crée la clé au besoin. HKLM : seulement si l'app tourne en admin.
pub fn set(root: HKEY, key: &str, name: &str, data: Data) -> bool {
    unsafe {
        let mut h = HKEY::default();
        if RegCreateKeyExW(root, &HSTRING::from(key), None, PCWSTR::null(), REG_OPTION_NON_VOLATILE, KEY_SET_VALUE, None, &mut h, None).is_err() {
            return false;
        }
        let name = HSTRING::from(name);
        let r = match data {
            Data::Delete => RegDeleteValueW(h, &name),
            Data::Dword(v) => RegSetValueExW(h, &name, None, REG_DWORD, Some(&v.to_le_bytes())),
            Data::Binary(b) => RegSetValueExW(h, &name, None, REG_BINARY, Some(b)),
            Data::Sz(v) => {
                let bytes: Vec<u8> = v.encode_utf16().chain([0]).flat_map(u16::to_le_bytes).collect();
                RegSetValueExW(h, &name, None, REG_SZ, Some(&bytes))
            }
        };
        _ = RegCloseKey(h);
        r.is_ok()
    }
}
