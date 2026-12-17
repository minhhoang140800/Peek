//! Peek: SVG rendered with resvg into a still RGBA frame. Small drawings are
//! rasterized at 2048 px on the long side so zooming stays sharp.
use super::{DecodedImage, DecodedImageFrame, ImageDecodeError, check_current};
use resvg::{tiny_skia, usvg};
use std::path::Path;
use std::sync::OnceLock;
use std::time::Duration;

const TARGET_LONG_SIDE: f32 = 2048.0;
const MAX_LONG_SIDE: f32 = 8192.0;

pub(crate) fn handles(path: &Path) -> bool {
    path.extension()
        .and_then(|extension| extension.to_str())
        .is_some_and(|extension| matches!(extension.to_ascii_lowercase().as_str(), "svg" | "svgz"))
}

/// System fonts load once, the first time an SVG actually contains text.
fn fonts() -> &'static usvg::FontdbResolver {
    static FONTS: OnceLock<usvg::FontdbResolver> = OnceLock::new();
    FONTS.get_or_init(usvg::FontdbResolver::system)
}

fn failure(message: impl std::fmt::Display) -> ImageDecodeError {
    ImageDecodeError::Open(std::io::Error::other(format!("could not render SVG: {message}")))
}

pub(crate) fn decode(
    path: &Path,
    byte_limit: usize,
    is_current: &dyn Fn() -> bool,
) -> Result<DecodedImage, ImageDecodeError> {
    check_current(is_current)?;
    let data = std::fs::read(path).map_err(ImageDecodeError::Open)?;
    check_current(is_current)?;
    let options = usvg::Options {
        resources_dir: path.parent().map(Path::to_path_buf),
        ..Default::default()
    };
    let resolvers = usvg::Resolvers {
        font: fonts(),
        ..Default::default()
    };
    let tree = usvg::Tree::from_data(&data, &options, &resolvers).map_err(failure)?;
    let size = tree.size();
    let long = size.width().max(size.height()).max(1.0);
    let scale = if long < TARGET_LONG_SIDE {
        TARGET_LONG_SIDE / long
    } else {
        (MAX_LONG_SIDE / long).min(1.0)
    };
    let width = (size.width() * scale).round().max(1.0) as u32;
    let height = (size.height() * scale).round().max(1.0) as u32;
    if u64::from(width) * u64::from(height) * 4 > byte_limit as u64 {
        return Err(ImageDecodeError::TooLarge);
    }
    check_current(is_current)?;
    let mut pixmap = tiny_skia::Pixmap::new(width, height).ok_or(ImageDecodeError::TooLarge)?;
    resvg::render(
        &tree,
        tiny_skia::Transform::from_scale(scale, scale),
        &mut pixmap.as_mut(),
    );
    check_current(is_current)?;
    let mut rgba = Vec::with_capacity(width as usize * height as usize * 4);
    for pixel in pixmap.pixels() {
        let color = pixel.demultiply();
        rgba.extend_from_slice(&[color.red(), color.green(), color.blue(), color.alpha()]);
    }
    Ok(DecodedImage {
        animation_plays: 1,
        format: "SVG",
        frames: vec![DecodedImageFrame {
            width,
            height,
            rgba,
            delay: Duration::ZERO,
        }],
    })
}
