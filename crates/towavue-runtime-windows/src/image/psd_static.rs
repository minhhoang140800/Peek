//! Peek: PSD preview from the document's flattened composite image.
use super::{DecodedImage, DecodedImageFrame, ImageDecodeError, check_current};
use std::path::Path;
use std::time::Duration;

pub(crate) fn handles(path: &Path) -> bool {
    path.extension()
        .and_then(|extension| extension.to_str())
        .is_some_and(|extension| extension.eq_ignore_ascii_case("psd"))
}

pub(crate) fn decode(
    path: &Path,
    byte_limit: usize,
    is_current: &dyn Fn() -> bool,
) -> Result<DecodedImage, ImageDecodeError> {
    check_current(is_current)?;
    let data = std::fs::read(path).map_err(ImageDecodeError::Open)?;
    check_current(is_current)?;
    let document = psd::Psd::from_bytes(&data).map_err(|error| {
        ImageDecodeError::Open(std::io::Error::other(format!("could not read PSD: {error}")))
    })?;
    let (width, height) = (document.width(), document.height());
    if u64::from(width) * u64::from(height) * 4 > byte_limit as u64 {
        return Err(ImageDecodeError::TooLarge);
    }
    let rgba = document.rgba();
    if rgba.len() != width as usize * height as usize * 4 {
        return Err(ImageDecodeError::Empty);
    }
    check_current(is_current)?;
    Ok(DecodedImage {
        animation_plays: 1,
        format: "PSD",
        frames: vec![DecodedImageFrame {
            width,
            height,
            rgba,
            delay: Duration::ZERO,
        }],
    })
}
