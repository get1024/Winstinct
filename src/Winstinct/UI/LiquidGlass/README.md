# Live window glass

`LiveGlassBackdrop` binds the palette and dictation HUD to the Windows compositor through Avalonia's `AcrylicBlur` transparency level. Each window owns one instance. The transparent fallback still transmits changes behind the window if native blur is unavailable. The system controls acrylic availability and blur strength.

## Composition

For a pixel at position `p` and time `t`, the display color is

```text
display(p,t) = C(p) + T(p) · blur(desktop(p,t))
```

Skia writes premultiplied color `C` and alpha `1 − T`. DWM supplies the time-dependent term. A background video does not schedule a palette repaint. The live shader uses a neutral scrim in the interior, a signed distance to the panel boundary, and Schlick reflectance along the bevel. The desktop pixels stay in the compositor, so the live shader cannot displace individual RGB samples from the desktop. The separate `LiquidGlassSurface` lenses can still refract content drawn inside the app.

The footer sits over an empty, already blurred part of the panel. Its buttons and notice add only tint and highlights with source-over blending. Their transmission is the panel transmission multiplied by the local transmission. They never sample the contents of a partially repainted frame.

The floating menu samples list content for refraction. Pass the GPU recording context to `SKImage.Subset` when cropping a texture. `GlassLens.MenuSample` retains the shader and its two input images for one menu draw operation. A partial repaint such as a blinking caret reuses the clean inputs. A full repaint, a new operation, a transform change or a device change replaces them. DWM continues to composite the changing desktop through the menu's alpha.

## Window integration

1. Use a transparent borderless window with a centered `LiquidGlassPanel`, explicit width and height, and a uniform gutter.
2. Construct `LiveGlassBackdrop(window, panel, gutterDip)` once before the first show. Call `UpdateClip(scale)` after setting the panel height and corner radius. DPI changes trigger a clip update automatically.
3. The backdrop owns the HWND region. `GlassOutline.Build` preserves every physical pixel touched by the superellipse. The live shader integrates coverage over the pixel using the local normal, so a binary window region cannot cut through the antialiasing ramp.
4. Use `GlassCorner.FromRadius` for the exponent and extent of each corner. The menu path follows the same curve as the shader, including the two different bottom radii. A clipped backdrop layer already has coverage from the path. Only the stand-alone footer overlay needs its own mask.

Studio screenshots and optical fixtures explicitly attach a `BehindWindowCapture` to supply their own source image. Avoid attaching one to an interactive window.

## Windows desktop checks

Use an unlocked, unobstructed desktop. These Debug checks show test windows and write measurements to the specified folder.

```powershell
dotnet build src/Winstinct/Winstinct.csproj -c Debug -p:Platform=x64
$exe = (Get-Item src/Winstinct/bin/x64/Debug/net10.0-windows10.0.22621.0/Winstinct.exe).FullName
foreach ($suite in 'live', 'summon') {
    $env:WINSTINCT_VERIFY_SUITE = $suite
    Start-Process -FilePath $exe -ArgumentList "--verify TestResults/$suite" -WindowStyle Hidden -Wait
}
Remove-Item Env:WINSTINCT_VERIFY_SUITE
```

`live` checks background changes during a single summon, native blur, the transparent gutter, movement, resizing and light mode. It samples both halves of each footer button, checks footer hit testing, and compares the menus before and after a narrow repaint. Review the neutral and high-contrast captures for all four corners. Pixel timings are sampling estimates. Process CPU includes the animated test window and excludes DWM. `summon` checks for stale colors during repeated opens and immediate dismissals.

Run `dotnet test --project tests/Winstinct.Core.Tests -c Release` for the window region and `dotnet test --project tests/Winstinct.Desktop.Tests -c Debug -p:Platform=x64` for the shader, menu rim, fractional coverage and partial redraw checks.
