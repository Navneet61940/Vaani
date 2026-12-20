# Vaani avatar (user and developer guide)

Vaani is an AI assistant, not a person. The avatar never pretends otherwise: the About page and the presence label say so.
Everything is native Direct3D 11 (hardware adapter, WARP software fallback). There is no HTML, no WebView and no video playback.
The reference video (`girl.mp4`) is a LOOK reference only; it is never played or shipped.

## What you see

- A stylised full-body figure drawn as a translucent blue-violet hologram (rim glow, glowing eyes, flowing hair, falling code
  rain, glowing floor). The chat view collapses her to a bust so the face stays readable.
- A real face: lip-sync from SAPI visemes (mouth shapes aa, ih, ou, ee, oh and closed lips for b/m/p), blinking, gaze,
  breathing, a listening pose, and an emotion per reply (neutral, warm, happy, amused, curious, thinking, concerned,
  apologetic, serious, surprised).
- The face never contradicts the words: refusals, errors, stop acknowledgements, low-confidence "please say it again" and
  permission denials can only look apologetic, serious, concerned or neutral (see `EmotionPolicy`).
- State tints: idle blue, listening brighter cyan, thinking slow violet pulse, speaking warm pulses with the voice, error amber,
  stop-all (E-STOP) dim red and still.

## Choosing a model

Vaani loads any VRM file (VRM 1.0 and VRM 0.x).

1. Settings > Avatar > "VRM model file" (setting `avatar.model.path`): type a path or press Browse. Clear goes back to step 2.
2. Empty setting: the first `*.vrm` (name order) in `%LOCALAPPDATA%\Vaani\avatar\`.
3. Nothing found, or the file cannot be used: the built-in clay bust is shown with an honest label ("no VRM model loaded").
   A file that cannot be used gives a typed reason (file not found, not a .vrm file, file is empty, truncated, not a VRM,
   limits exceeded, ...) in Settings and in the diagnostics line; the shell never crashes on a bad file.

### Avatar chooser (Settings > Look > "Choose avatar")

Cards with name, short description, a licence line read from the model file's own VRM meta (or "unknown"), whether it can be used now,
and a Select button. Select stores `avatar.model.path` (cleared for Vaani's default look) and the presence reloads it at once; with no
renderer attached the card says it shows after a restart. "Check again" re-reads the disk; every Select re-checks the entry first.

- The list comes from a catalogue, not from code: `src/VAANI.Shell/Assets/avatar/catalogue.default.json` is embedded in
  Vaani.exe (only Vaani's default look, no file path). You can change it without a rebuild in `<data root>\avatar-catalogue.json`
  (same schema; entries merge by id, `"hidden": true` removes one, a new id is added; `%ENV%` and `{data}` are expanded). An
  override that cannot be read is reported on the card.
- Vaani loads VRM only: a folder or a file in another format (FBX, GLB, OBJ ...) is shown as needing conversion and cannot be selected;
  a folder becomes selectable once a `.vrm` is put in it.
- Entries whose licence is unknown are hidden (the default is always kept).
- Code: `Presence/AvatarCatalogue.cs` (load, probe, licence, sale rule), `ViewModels/AvatarChooserViewModel.cs`, meta-only reader
  `VAANI.Render/Vrm/VrmMetaReader.cs`, texts `Theme/UiTextAvatarChooser.cs`. Tests: `Avatar/Shell/AvatarChooserTests.cs` (PNGs of the real
  card when `VAANI_AVATAR_PNG_DIR` is set).

Settings > Avatar also has: lip-sync timing (-125..+45 ms, default 0; shifts the mouth against the audio),
hologram quality (`avatar.hologram.quality`: low / medium / high, default medium) and "reduce motion"
(`avatar.reduceMotion`: less flicker and rain; it also follows the Windows "show animations" switch).

Setting keys: `avatar.model.path`, `avatar.lipsync.latencyMs`, `avatar.hologram.quality`, `avatar.reduceMotion`.

## About and diagnostics

- About shows `Avatar: <name> (VRM) - <licence>` taken from the loaded model's own meta (Japanese titles and authors are shown
  intact). The attribution line is shown ONLY when the model's meta asks for it (for example "Seed-san by VirtualCast, Inc.,
  VRM Public License 1.0"); a model that says credit is unnecessary shows none. Nothing is keyed to a file name.
- The diagnostics line (tooltip of the presence and under About) is one human-readable line: model, lip-sync truth, expression
  gaps and device. If the voice gives no viseme data the line says `lip-sync: approximate (no viseme data)`; the mouth is then
  driven by loudness only and is never presented as real lip-sync. If a model lacks an expression (for example VRM 0.x models
  have no "surprised"), the face engine falls back to a bone pose and the gap is listed: `expressions missing in this model: ...`.

## Your own head (OBJ + textures)

Besides VRM models, Vaani can show a textured head and shoulders scan that YOU drop in. **Vaani ships no such pack** (the owner's own pack has unknown
licence terms and is never in the repository or the installer). With no pack installed the built-in head is shown and the diagnostics line says so.

Folder: `%LOCALAPPDATA%\Vaani\models\avatar\` (set `VAANI_MODELS_DIR` to use `<that>\avatar` instead). Put these files in it (a `MHHighPack` sub folder is also found):

| File | Needed | What |
|---|---|---|
| `model.obj` | yes | head + bust, Y up, +Z front, about 1 unit = 1 cm, UVs in `vt` (MetaHuman-style proportions: eyes, nose and lips are found from the mesh by proportion) |
| `texture_diffuse.png` | yes | colour map (read at 2048 px wide at most) |
| `texture_normal.png`, `texture_specular.png` | no | tangent-space normal map and specular map |
| `model_expression.obj` | no | same vertex count as `model.obj`: used as a morph target (smile weight) |

What Vaani adds that a scan does not have (all our own geometry, no third-party asset): eyeballs (sclera, grey-green iris, pupil, glossy highlight), upper
eyelids with blinks, eye saccades, painted scalp hair plus about 5000 long straight hair locks in light-brown / ash-blonde, crystal drop earrings, teeth,
a plain top, and a jaw / lip rig that opens the mouth from the visemes or the loudness envelope. Lighting is a warm key, a cool fill and a warm rim (no blue tint).

Honest limits: the hair is geometry cards with a Kajiya-Kay shader, not simulated strands; the supplied `model_expression.obj` moves the lips by at most
0.65 mm, so mouth shapes come from the jaw / lip rig, not from that file; a pack that does not follow human head proportions will need landmark tuning in
`PortraitPack`. A pack that cannot be read gives a typed reason (file missing, no geometry ...) in the diagnostics line and the built-in head stays.
Code: `src/VAANI.Render/Portrait/` (loader, props, shader, renderer), `src/VAANI.Shell/Presence/PortraitImageDecoder.cs`. Test:
`Avatar/PortraitRenderTests.cs` (set `VAANI_PORTRAIT_PACK` to a pack folder; skipped when none is installed).

## Your own photo (Photo portrait, the default)

Vaani can animate ONE photograph of a face. The photo is used as the face itself (nothing is generated or re-painted from it), so she looks
like the picture. **Vaani ships no photo.** Without one, the 3D scan (if installed) or the built-in head is shown, with a typed notice.

Folder: `%LOCALAPPDATA%\Vaani\models\avatar\photo\` (with `VAANI_MODELS_DIR` set: `<that>\avatar\photo`). Two files:

| File | What |
|---|---|
| `portrait.png` (any name, set in the profile) | the photo: front-facing, mouth closed, eyes open, a plain flat background. 384 px or more; longer than 2048 px is shrunk |
| `photo-portrait.json` | landmark profile, format `vaani-photo-portrait/1` |

Profile fields (all points are `[x, y]` in photo pixels, origin top left):

- `image`, `size` `[w, h]` (checked against the picture), `faceEllipse` `[cx, cy, rx, ry]` (area that is meshed finely and framed),
- `background`: `color` `[r,g,b]` of the backdrop, `tolerance` `[low, high]` colour distance (below low = backdrop, above high = person),
  `fade` `[left, top, right, bottom]` soft edge in px, `rim` colour and `rimStrength` (the rim light that separates her from the stage),
- `eyeL`, `eyeR`: `iris`, `irisRadius`, `outer`, `inner`, `upperLidY`, `lowerLidY`, `creaseY`; `browL`, `browR`, `noseTip`,
- `mouth`: `left`, `right` (corners), `seamY` (where the closed lips meet), `upperLipTop`, `lowerLipBottom`, `maxOpenPx` (jaw travel at full open),
- `chin`, `jawL`, `jawR`, and `earrings` `[{top, bottom, radius}]` for anything that hangs and should swing.

A wrong profile gives a typed reason (point outside the picture, seamY not between the lips, size mismatch ...) and the built-in head stays.
How to find the numbers: open the photo in any image viewer that shows pixel coordinates and read the points off; the profile of the
development photo took about ten minutes. Vaani does not run a landmark detector on its own (no permissively licensed one is bundled).

How it moves (CPU, deterministic, about 9 ms a frame at 480x600): the photo is a triangle mesh (4 px cells near the face). The lip seam is a CUT in the mesh:
the lower half moves down with the jaw and the strip between the halves is drawn as the inside of the mouth (dark gradient, tongue, teeth). Visemes
set jaw, lip width (ee), rounding (oo, oh) and closure (b, m, p); loudness scales the opening, and when the voice gives no visemes the loudness alone drives the jaw.
Also: blinks (eyelid remap), eye saccades and gaze, brows, breathing, head sway and a small parallax, earring pendulum, listening / thinking / speaking poses,
vignette and rim light, background matte.

Setting: Settings > Look > "Avatar style" (`avatar.style`): Photo portrait (default when the photo is installed), 3D scan, Built-in.
Auto = photo, else scan, else built-in. A style that is chosen but not installed shows the built-in head and says so.

### Avatar look: Natural (default) or Hologram smoke

Setting: Settings > Look > "Avatar look" (`avatar.look`, "natural" or "hologram"), next to "Avatar style". It applies to the Photo portrait only; with the
3D scan or the built-in head the box is disabled and says so. Natural, the default, is the photo in its own colours (coral lips, warm skin, ash hair, no tint).
Hologram smoke is a light, optional projection look on top of the same photo:

- the face, and above all the lips, are exempt: skin, lip and eye colours are the photo's own, with no tint, scanlines, flicker or bloom there;
- outside the face only a light cool overlay (a light tint) and a cyan rim glow along the silhouette, scanlines at low opacity, a faint flicker, and rare
  short glitch slices (never over the mouth while she speaks);
- smoke: a precomputed tileable noise table advected upwards erodes the neck, shoulders and hair ends into soft wisps; fine, transparent wisps and a few floating
  particles gather mainly below the chin and behind the shoulders, and puff a little with loudness (calmer when idle, brighter while she speaks);
- a soft projector base ring and a faint light cone under the figure; the picture edges fade out so no rectangle shows.

The face (ellipse around the face down to the chin) is never eroded: it stays at least 85 % visible. "Reduce motion" (Settings, or the Windows animation switch)
slows the smoke and turns flicker and glitches off.

Lips: at rest the mouth is the photo, pixel for pixel (a test compares the rendered rest frame with the source at the same scale). When she speaks the dark
lip-line crease of the photo is not stretched into the opening (the rows next to the cut take the colour of the lip beside them, only between the corners), the
inner mouth has a soft shadow and quieter teeth, and the teeth only show once the opening is clearly there.

Cost: CPU only, `HologramSmokeFx` (src/VAANI.Render/Portrait), about 6 ms a frame at 480 x 640 on a 20-thread PC (the photo warp is about 9 ms on top; the 30 fps
budget is 33 ms). The noise is a lookup table, the passes run in parallel row bands, nothing is allocated per frame. VAANI.Render is built optimised also in Debug
(the app is run from Debug builds; unoptimised the effect was about nine times slower).

Honest limits (this is 2.5D warping of one picture, not a neural talking head):

- Teeth and the inside of the mouth are DRAWN, not taken from the person; they look fine at conversation size, plastic when you zoom in.
- A closed eye is the photo's eyelid squeezed together; lashes become a dark stripe. It reads as a blink, not as a real closed eye.
- Hair moves as a gentle shear / sway of the mesh; there is no strand motion. The head turns by a few degrees at most (parallax), never to a profile.
- The source photo sets the sharpness: a 384 px picture is soft in a large window.
- A neural talking head (MuseTalk / LivePortrait class) would add true mouth interior, per-phoneme lip detail, natural head motion and expression
  from the same photo; it needs a GPU, large model files and licences that must be checked per model, so Vaani does not bundle one.

Code: `src/VAANI.Render/Portrait/` (`PhotoPortraitProfile`, `PhotoPortraitPack`, `PhotoPortraitRenderer`, `HologramSmokeFx`, `PortraitMouth`, `IPortraitAnimator`),
`src/VAANI.Shell/Presence/RenderedAvatarSurface.cs`. Tests: `Avatar/PhotoPortraitTests.cs` (synthetic face), `Avatar/HologramSmokeTests.cs` (noise, dissolve, face visibility, Natural unchanged, frame time), `Avatar/Voice/LipSyncChainTests.cs`.

## Code hologram (full-body woman made of code)

Settings > Look > "Avatar style" > **Code hologram** (setting `avatar.style` = `code`). It needs no file at all and the default style does not change.
She is a full-body young woman made of glowing blue / cyan / violet light and thousands of tiny code glyphs (0 1, hex digits, symbols, katakana-like shapes):
a bright rim along the whole body, long hair of 300 luminous strands streaming sideways in the wind with glowing particle tips, glowing eyes and a smile,
feet on a faint glowing floor with pulsing rings, a black background with faint falling code rain and floating particles.
The "Avatar look" box is disabled for this style (it only applies to the Photo portrait).

**Animation.** Glyphs shimmer and scroll down inside the body (every column at its own speed), a scan band sweeps from head to feet, the hair sways and
streams, she breathes and sways a little, blinks (the eye glow dims) and the eyes pulse. Listening: brighter eyes. Thinking: faster code, gaze up and aside.
Speaking: the body pulses brighter with the loudness and a ripple runs down it. Stopped (kill switch): dim and still. Reduce motion calms all of it.

**Lip-sync.** The mouth is a luminous lip line that opens into a bright aperture (white band for the upper teeth, a bluer lower part). It is driven by the
same `PortraitMouth` as the photo portrait (SAPI visemes: Open / Wide / Round, and the loudness envelope of the audio that is really played), so the same
timing setting applies. At full-body framing the face is only about 60 px wide, so the camera **pushes in slowly to head and shoulders while she speaks**
(the mouth is then 40+ px wide) and eases back out about a second after she stops. `CodeHologramRenderer.Framing` can pin Bust or FullBody
(Auto is the default; there is no Settings box for it yet).

**Your own look target (optional, local only: reference-guided mode).** Put two files in `%LOCALAPPDATA%\Vaani\models\avatar\code\` (`VAANI_MODELS_DIR` is honoured like for the
other styles): `reference.png`, a picture of a glowing figure, and `code-hologram-ref.json`, its landmarks in the picture's own pixels:

```json
{ "formatId": "vaani-code-hologram-ref/1", "size": [456, 807],
  "eyeL": [240, 93], "eyeR": [270, 93], "eyeRadius": 7,
  "mouth": [256.5, 120, 13],            // centre x, y, half width of the smile
  "head": [256.5, 92, 27, 45],          // centre x, y (eye level), rx, ry (down to the chin)
  "topY": 33, "floorY": 799, "bodyCx": 256, "hairTopY": 30, "hairBottomY": 500,
  "bodyLeft":  [[0,190],[150,184],[300,170],[450,140],[807,140]],    // (y, x): where the body and arms end on the left; hair beyond is animated
  "bodyRight": [[0,300],[150,332],[300,354],[450,362],[807,365]] }
```

When both files are present the figure is the picture itself, prepared once at load (about 0.2 s): the faint rain is removed (it is dimmer than the figure; the figure is
found by a brightness threshold, closing, hole filling and the largest piece), the body and the hair outside the corridor become two layers, and the body mask is baked
for the rim glow. Every frame animates it: speckle shimmer, fine code glyphs over the lit parts, a scan band, breathing, a displacement wave on the hair that is zero at
the roots and grows towards the tips (plus particles drifting off the tips), eye pulse and blink (the eyes are blended into the skin colour), the static smile blended away
and the luminous mouth drawn on top at the mouth landmark, the same lip-sync, camera push-in, state colours and loudness pulse. A reference or profile that cannot be used
(wrong size, missing fields, unreadable picture) keeps the built-in figure and the caption says why; with no files the built-in figure is used. The picture and the profile
are the person's own: the folder is in `.gitignore`, never commit them. Limit: in the close-up the picture is magnified (bilinear), so it is softer than at full body; the
glyph layer keeps the detail lively but a 456 x 807 source cannot be sharp at head-and-shoulders size.

**How it is drawn (and why).** On the CPU, like the photo portrait, into a float additive buffer, then bloom and a tone curve:
a GPU path would need a second shader pipeline, a software-device fallback and a readback for the same frame, while the CPU path is deterministic, testable
headlessly and needs nothing installed. The body is baked once into a 640 x 1136 "figure space" field (soft inside edge, rim, shade, outer glow, face weight)
from the procedural silhouette (rounded cones and a torso width profile joined with a smooth minimum, then an exact distance transform) or from the body mask of the reference.
Per pixel the frame maps screen to figure space (camera zoom, sway), samples the field and a glyph grid whose density and brightness follow the shade
(head and chest brighter, middle of limbs darker, so it reads volumetric). The glyph atlas is rendered at start from fonts that ship with Windows (Consolas, MS Gothic;
nothing is bundled); without them a built-in 5 x 7 pixel font is used. Hair, particles, floor and face are additive splats. Work is split into whole rows with
`Parallel.For`, all tables and buffers are allocated once (on resize), the output is deterministic for a seed and a sequence of `Update(dt)` calls.

**Performance.** About 8-13 ms per frame at 450 x 800 on an 8-core PC (built-in figure 11-13 ms, reference-guided 8-10 ms; idle and speaking), measured by `CodeHologramRenderer.LastFrameMs`; the test allows 45 ms
so a loaded test run does not fail. The stage is rendered at its own pixel size (scaled down on a software device like the other styles).

## Lip-sync chain (what drives the mouth)

1. The Windows voices (OneCore and classic SAPI) give timed viseme events (SAPI ids v0..v21) AND the audio; Vaani also measures the loudness of the
   audio in 40 ms frames. Measured on this machine: David, Zira, Mark (en-US) 43 visemes per sentence; Kalpana, Hemant (hi-IN) 20; all with 100+ loudness frames.
2. The Piper voices give no visemes at all, only audio: the mouth follows the loudness and the diagnostics line says `lip-sync: approximate`.
3. Events are held back until the audio clock reaches them, then raised as `Viseme` / `Envelope`, relayed by the runtime as `AvatarEvent`
   (silence frames carry `EnvelopeFrame = true`, so a loudness of 0 closes the mouth), and drawn by the active avatar.
4. Speech that is not a reply (Settings "test voice", spoken alerts) moves the mouth too; presence returns to idle when the frames stop.
5. Every utterance writes one `avatar.mouth` log line (style, viseme frames, loudness frames, peak, largest jaw opening) so a still mouth can be diagnosed from the log.

## Licence and attribution rules (read before shipping any model)

- Vaani ships NO avatar model. The clay bust is our own asset.
- A VRM model carries its own licence in its meta; Vaani shows it and does not override it. Before bundling or redistributing a
  model you must read its licence and the author's terms (VRM Public License 1.0, VRoid Hub conditions, CC terms, ...).
- Show attribution whenever the meta requires it (`creditNotation` / licence). Vaani does this automatically in About.
- Never use a model against its stated permissions (commercial use, redistribution, modification, violent/sexual use ...).

### Dev-asset policy

`dev-assets/` is gitignored and DEV ONLY. It holds the two models used for development and the selftest:

| File | Format | Note |
|---|---|---|
| `dev-assets/Seed-san/Seed-san.vrm` | VRM 1.0 | VirtualCast, VRM Public License 1.0 |
| `dev-assets/VRoid-pixiv/2818922592115760586.vrm` | VRM 0.x | VRoid Hub model, licence "Other" (Hub terms not yet read; shipping undecided) |

They are never committed, bundled, packaged by the installer or used by tests that must pass on a clean checkout: tests that
load them are skipped with an honest message when the file is absent. Committable tests use synthetic VRM files generated in
the test itself.

## Developer notes

- Shell seam: `IAvatarSurface` (state, notice) + `IAvatarHostPort`. The rendered presence (`RenderedAvatarSurface`) also
  implements `IAvatarModelControl` (loaded model facts, apply model path and options) and the `IVisemeSink` forwards
  visemes, loudness, emotion (`PushEmotion`) and "has real viseme data" (`SetVisemeData`) to it.
- Pure helpers (no WPF, no GPU, unit tested): `AvatarModelDiscovery`, `AvatarDiagnostics`, `AvatarOptions`, `AvatarStateMapping`.
- Settings/About view-model: `AvatarSettingsViewModel` (`SettingsViewModel.Avatar`). Strings: `UiText` keys `settings.avatar.*`,
  `about.avatar.*`, `avatar.diag.*` in English, Hindi and Hinglish.
- Contracts between the render, face and hologram parts: `docs/AVATAR_CONTRACTS.md`. Research: `docs/AVATAR_FACE_RESEARCH.md`.

### Selftest

```
Vaani.exe --selftest <contact.png> --fake-runtime --avatar-sequence <dir> [--avatar-model <a.vrm>]... [--size WxH]
```

Renders offscreen (no window shown, no microphone, no speakers, no network) for each model: idle, listening, thinking, speaking
with the five mouth shapes aa ih ou ee oh, happy, concerned, apologetic, surprised, and stop-all engaged, as
`<dir>\<model>_NN_<state>.png`, plus a contact sheet per model and one with all models. With no `--avatar-model` it renders the dev
models under `dev-assets` that exist (a missing one is reported and skipped, never faked), otherwise the discovered model or the
clay bust.

### Tests

`src/VAANI.Tests/Avatar/Shell/**` (options, discovery, diagnostics, settings view-model, command line, bridge) plus the
existing `VAANI.Tests.Shell.*` suites. Run: `dotnet test src/VAANI.Tests --filter "FullyQualifiedName~Avatar.Shell"`.
