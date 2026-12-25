# Ensemble Lights

**Warning: flashing lights.** The light show has flashing lights, quick changes in brightness and moving beams, which can cause seizures in people with photosensitive epilepsy. No lights are shown until you answer the warning in game. Calm mode takes out the flashes and makes the lights dimmer and slower. It lowers the risk but cannot remove it.

## Install
1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste `https://raw.githubusercontent.com/golgiApp/EnsembleLights/master/repo.json`, tick **Enabled**, and click the **+** button. Then click **Save**.
3. Type `/xlplugins`, search for **Ensemble Lights**, and click **Install**. Updates arrive automatically.

Dalamud gives limited support for custom repositories; see https://dalamud.dev/plugin-publishing/custom-repositories.

If you used a dev-plugin copy before (0.5.4 or earlier), remove it from `/xlsettings` → **Experimental** → **Dev Plugin Locations** first. Your settings carry over.

## Building
This is a standard Dalamud plugin based on [goatcorp/SamplePlugin](https://github.com/goatcorp/SamplePlugin). It uses `Dalamud.NET.Sdk` 15.0.0 (API 15). Open `EnsembleLights.slnx` in Visual Studio, Rider or VS Code with the C# Dev Kit, or run `dotnet build -c Release` with the .NET 10 SDK and XIVLauncher installed. GitHub Actions builds every push. Pushing a tag such as `v0.5.5` publishes a release and updates `repo.json`.

## New in 0.5.16
- The window no longer opens by itself when you log in. Type `/elights` to open it, or turn on **Display on startup** on the **Setup** page (under **Your view** for viewers) to have it open for you. The flashing lights warning still appears until you answer it.

## New in 0.5.15
- The window now has three pages. **Setup**: lights on or off, position, timing and which client draws. **Visuals**: colours, shape, size and single lights, all on one page. **Tracks**: what each track lights up.
- Click a section title on **Visuals** to fold it away. It stays folded.

## New in 0.5.14
- The window has the standard Dalamud title bar, so it can be minimised, pinned and closed like any other.
- **Window opacity** makes the window background see-through. It is on the **Setup** page, or under **Your view** for viewers.

## New in 0.5.13
- **Rig height** raises or lowers everything that hangs, by up to 10 m. The floor beams stay on the ground. Viewers have their own setting.
- The window is rebuilt with its own look and a side menu.

## New in 0.5.12
- Parts of the rig now cover each other correctly from every angle, not only from the audience.

## New in 0.5.11
- Flashing lights warning before any lights are shown, and a calm mode.
- **Note names** under the picture on the **Visuals** page switches the note names on or off.
- Names and titles no longer cut holes in the rig when 3D Resolution Scaling is below 100. The lights pass over them.

## New in 0.5.10
- The rig stays in place while the camera moves. In 0.5.9 it was shown one frame late.
- With the game's **3D Resolution Scaling** below 100, the rig is cut out in small rectangles around the game's UI and name plates. At 100 it follows their exact shape.

## New in 0.5.9
- **Watching a band:** type `/elights` and choose **Watching**. This screen changes only your own view. Press **Match to the music** before the band starts a song; you only need it once, unless the lights seem off later. Background music, sound effects, voices, system sounds and ambience go quiet for up to 25 seconds while it listens, then return. No recording is saved.
- **One band client draws.** The character chosen under **Setup** is the only band client that shows the lights, including while nothing is loaded and in cross-world parties.
- **Amount of lights:** small, medium or full, with options to hide the trusses and the lights that are off.

## New in 0.5.7 and 0.5.8: drawn in the world
The rig now uses the game's depth information. Characters, walls and props in front of the rig hide it. The drawing code is adapted from [Pictomancy](https://github.com/sourpuh/ffxiv_pictomancy).

## New in 0.5.5: audience mode
When a band plays near you, the rig appears around the performers and follows the notes your game receives from them.

**What it touches:** it reads the bard notes your game receives for the music you hear. It reads them after the game has used them, and it never changes, blocks or sends anything. No other data is read and nothing leaves your PC. To turn it off, untick **Show the lights** on the watching screen in `/elights`.

## New in 0.5.4

Load an arrangement with a clear opening, open /elights on the lighting host, and click **Calibrate host audio** before playback. Once the status says **Ready**, start the ensemble from the beginning at normal speed. Windows captures the host FFXIV process. The plugin temporarily sets BGM, sound effects, voice, system sounds and ambience to zero and preserves the Master and Performance settings. Leave Performance audible. It compares multiple opening attacks against assigned MIDI parts, including any written rest. No audio recording is saved.

On a match, the delay is stored with the rig settings for subsequent songs. Cancel, stop, song change, capture failure and timeout restore the host mix. A failed measurement preserves the previous delay. To recalibrate, use another song with a clear pitched opening if the first one is difficult to detect. The capture measures rendered game audio; use the existing fine adjustment for additional Bluetooth or external speaker latency.

## New in 0.5.3
- Stage: Shape change speed adjusts hoist travel from 0.1x to 4x. Pause motion holds the hardware and aim while notes, colours and flashes continue. Vertical wave adds a travelling lift to each formation. Wave uses its existing motion.
- For early lights on the host, restart a familiar song at normal speed and click Tap first audible note on the opening attack. Refine with the delay buttons. The host delay buffers song position and identity through starts, stops, and playlist advances; adjustable up to 10 seconds.
- Hover over the stage controls for short operating tips.

## New in 0.5.2
- The rig keeps drawing when you hide the game UI (Scroll Lock), in cutscenes and in gpose. The monitor window still hides with the UI.

## New in 0.5.1
- **No more constant spinning.** The bars no longer "unwind" after a spin. The auto show never spins them; Spin is now a manual button only. Ripple and Wave move more slowly. Otherwise the bars hold a position and change only when the section changes.
- **Light delay.** MidiBard sends notes early to make up for instrument and network lag, so the lights ran ahead of the sound at the start and finished before it. They now wait for the *Light delay*, which defaults to 300 ms, and play out the end of the song. Use the -50 / -10 / +10 / +50 buttons under the header while the band plays until the flash blocks land on the snare you hear: lights early → add delay, lights late → take it away. The delay is saved.
- **One client runs the lights.** By default only the party leader's client draws the rig, so the other clients stay quiet and fast. On the **Setup** tab, choose a specific party member, or *every client*. All clients share the setting, so you can change it from any client with `/elights`. The other band clients don't draw it. Anyone outside the band who has Ensemble Lights sees the lights through audience mode.
## First in-game check (no band needed)
1. Stand where the band plays, facing the audience, and type `/elights test`. A synthetic seven-part band (piano, guitar, flute, kick, snare, bass, trumpet) plays a 32-second loop. In its second half (bars 8–15) the horn, bass and lead play the same syncopated riff, which should set off the **unison** flashes.
2. Type `/elights` to open the monitor. On the **Visuals** page, click the looks, click the shape buttons (V, X, Smile…) and watch the trusses move, then click a few heads in the picture to switch them off.
3. Walk into the audience and look back. Check the truss height against your characters, and check that the deck beams sit in the wings, clear of performers. Adjust with **Place rig here** and **Turn around** on the **Setup** page, or the size and height sliders on the **Visuals** page.
4. With the band, load a song in MidiBard and start the ensemble; nothing else is needed. Open the **Tracks** tab while it plays and try reassigning a track.

**Technical details** on the **Setup** page shows rig cost in ms per frame, the triangle count and fps. Please note those numbers with the band playing.

## The rig
It follows Phish's touring rig since about 2019: moving truss "sticks" on hoists, pixel bars, wash heads and floor beams.
- **12 moving trusses** in three rows of four, hung from a mother grid. Each can rise, fall and roll, so together they form shapes: Flat, V, Rooftop, Smile, Frown, X, Stagger and Wave. They move at about hoist speed, never snapping.
- **36 note heads**, three on each truss. Each row is one chromatic octave, C to B, left to right. The low row is the lowest octave in use, which covers the game's three-octave range. You can switch to *every octave*, where all C's light together, and so on.
- **12 pixel bars** with 8 cells each, one on every truss face. They tilt and pan as a sheet, fan, zigzag, ripple or helicopter spin.
- **4 flash blocks** on the low row, for downbeat and snare punches.
- **6 deck beams** in the wings: long narrow shafts for kick and bass.

Beams are brighter and longer than in 0.4. Brightness and Beam length sliders on the **Visuals** page let you push them further.

## Assigning tracks (live)
Each MIDI track can drive any mix of **Notes** (the 36-note grid), **Wash** (the colour of all heads), **Bars**, **Spots** (deck beams) and **Flash** (blocks). The Tracks tab shows a row per track with checkboxes; changes take effect immediately, even mid-song, and are remembered for that song. *Back to auto for this song* undoes them.

Priority: your choice for this song, then a channel rule (`/elights map <channel> <notes|wash|bars|spots|flash|none>`, applied to every song), then auto.

Auto assignment reads each track's notes:
- **Drums** (channel 10, or a name like "drum" or "perc"):
  - kick goes to deck beams
  - snare goes to flash blocks
  - cymbals and toms go to bars
- **Bass**, by name or by a low single-note line, goes to deck beams.
- **Sustained chords** go to the wash; **busy chords** go to the bars.
- **Everything else** (melodies) goes to the note grid.

Auto always gives the grid at least one melody and the wash one sustained part.

## Unison flash
When several tracks play the same rhythmic figure (a horn hit, a riff in octaves, a band stab), each shared note fires the flash blocks and bars. At the start of a new unison passage, the whole rig opens up in one **big flash**. Matching uses note onsets within 35 ms over the last 1.6 s, regardless of pitch.

Two settings on the **Tracks** tab control it:
- *Tracks needed*, 2–6; the default is 3.
- *Ignore steady pulses*, on by default, so four tracks of straight eighths don't strobe.

## Auto show
**Auto show** on the **Visuals** page turns on all three auto layers. Each can also be taken over separately by clicking a shape, bar mode or colour.
- **Energy** is measured from how many parts are playing and how dense they are. It sorts the music into quiet, building and peak sections, and a section has to last 4 s before it counts.
- **Shapes** change only at a section change or a big flash, and at most every 16 s:
  - quiet: flat, smile or stagger
  - building: V, rooftop, smile or stagger
  - peak: X, wave, frown or V
- **Bars** sit as a sheet when quiet, fan or zigzag when building, and ripple at the peak. A big flash at the peak spins them for 2.5 s.
- **Colours**: the long-run mood picks cool looks (deep blue, lavender, sea green, rainbow) for ballads and warm looks (dirty white, amber, magenta-teal, red-white) for driving music. Looks crossfade.
- **Tutti hits**: as in 0.4, a coordinated attack after space briefly opens the rig.

Stop, seek and song change clear all lighting state and send the trusses home. Track identity is kept before channel grouping, so an unassigned part sharing a channel with an assigned one stays dark. A chord that releases one note keeps the others lit.

## Commands
`/elights` opens the monitor. Also:
- `place`, `turn`, `test`, `auto`, `show`, `hide`
- `size 0.3–2.5`
- `map <channel> <targets…|none>`

## Limits
Each client draws its own rig. It doesn't relight the scenery or cast shadows. The ZuneBard reader is unchanged from 0.3 and was checked against ZuneBard 1.15.0.193; it uses internal members that a beta update may change.
