//! Peek: still images decoded by Windows Imaging Component codecs — HEIC/HEIF
//! (HEIF Image Extensions), JPEG XR, ICO/CUR, DDS and camera RAW (Raw Image
//! Extension). The file is read into memory first, so no handle stays open on
//! local or SMB folders while Windows decodes it.
use super::{DecodedImage, DecodedImageFrame, ImageDecodeError, check_current};
use std::path::Path;
use std::time::Duration;
use windows::Win32::Graphics::Imaging::*;
use windows::Win32::System::Com::*;

pub(crate) const EXTENSIONS: &[&str] = &[
    "heic", "heif", "hif", "jxr", "wdp", "hdp", "ico", "cur", "dds", "dng", "cr2", "cr3", "nef",
    "nrw", "arw", "srf", "sr2", "orf", "rw2", "raf", "srw", "pef", "kdc", "mrw", "3fr", "erf",
];

pub(crate) fn handles(path: &Path) -> bool {
    path.extension()
        .and_then(|extension| extension.to_str())
        .is_some_and(|extension| EXTENSIONS.contains(&extension.to_ascii_lowercase().as_str()))
}

struct Apartment(bool);
impl Drop for Apartment {
    fn drop(&mut self) {
        if self.0 {
            // Balances this thread's successful CoInitializeEx below.
            unsafe { CoUninitialize() };
        }
    }
}

fn failure(error: windows::core::Error) -> ImageDecodeError {
    ImageDecodeError::Open(std::io::Error::other(format!(
        "Windows could not decode this image (a codec extension from Microsoft Store may be needed): {error}"
    )))
}

pub(crate) fn decode(
    path: &Path,
    byte_limit: usize,
    is_current: &dyn Fn() -> bool,
) -> Result<DecodedImage, ImageDecodeError> {
    check_current(is_current)?;
    let bytes = std::fs::read(path).map_err(ImageDecodeError::Open)?;
    check_current(is_current)?;
    // An existing apartment of either kind is fine; only balance our own.
    let _apartment = Apartment(unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) }.is_ok());
    // SAFETY: every interface below lives on this thread for this call only;
    // CopyPixels writes into an owned buffer of exactly stride * height bytes.
    let (width, height, rgba) = unsafe {
        let factory: IWICImagingFactory =
            CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)
                .map_err(failure)?;
        let stream = factory.CreateStream().map_err(failure)?;
        stream.InitializeFromMemory(&bytes).map_err(failure)?;
        let decoder = factory
            .CreateDecoderFromStream(&stream, std::ptr::null(), WICDecodeMetadataCacheOnDemand)
            .map_err(failure)?;
        // Icons carry several sizes: show the largest.
        let count = decoder.GetFrameCount().map_err(failure)?.max(1);
        let mut best = (0u32, 0u32, 0u32);
        for index in 0..count {
            let frame = decoder.GetFrame(index).map_err(failure)?;
            let (mut w, mut h) = (0, 0);
            frame.GetSize(&mut w, &mut h).map_err(failure)?;
            if u64::from(w) * u64::from(h) > u64::from(best.1) * u64::from(best.2) {
                best = (index, w, h);
            }
            if count == 1 {
                break;
            }
        }
        let (index, width, height) = best;
        if width == 0 || height == 0 {
            return Err(ImageDecodeError::Empty);
        }
        let size = u64::from(width) * u64::from(height) * 4;
        if size > byte_limit as u64 || size > usize::MAX as u64 {
            return Err(ImageDecodeError::TooLarge);
        }
        check_current(is_current)?;
        let frame = decoder.GetFrame(index).map_err(failure)?;
        let converter = factory.CreateFormatConverter().map_err(failure)?;
        converter
            .Initialize(
                &frame,
                &GUID_WICPixelFormat32bppRGBA,
                WICBitmapDitherTypeNone,
                None,
                0.0,
                WICBitmapPaletteTypeCustom,
            )
            .map_err(failure)?;
        let mut rgba = vec![0u8; size as usize];
        converter
            .CopyPixels(std::ptr::null(), width * 4, &mut rgba)
            .map_err(failure)?;
        (width, height, rgba)
    };
    check_current(is_current)?;
    Ok(DecodedImage {
        animation_plays: 1,
        format: format_name(path),
        frames: vec![DecodedImageFrame {
            width,
            height,
            rgba,
            delay: Duration::ZERO,
        }],
    })
}

fn format_name(path: &Path) -> &'static str {
    match path
        .extension()
        .and_then(|extension| extension.to_str())
        .map(str::to_ascii_lowercase)
        .as_deref()
    {
        Some("heic" | "heif" | "hif") => "HEIF",
        Some("jxr" | "wdp" | "hdp") => "JPEG XR",
        Some("ico") => "ICO",
        Some("cur") => "CUR",
        Some("dds") => "DDS",
        _ => "RAW",
    }
}
