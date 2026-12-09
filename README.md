# Uno Platform Apps for Home Assistant

Build your own [Uno Platform](https://platform.uno) WebAssembly app in C# and XAML, and run it **inside Home Assistant**:

- as a **full-screen sidebar panel**, and/or
- as a **dashboard card** (`custom:uno-app-card`) on any existing dashboard.

Inside Home Assistant the app talks to HA through the frontend's existing, already-authenticated connection: no tokens, no extra ports. A small .NET SDK gives you typed access to states, actions, events and the HA theme.

> **Status:** experiment / preview. APIs may change.

## What's in the box

| Part | What it does |
| --- | --- |
| `custom_components/uno_ha` | Home Assistant integration. Serves app bundles from `<config>/uno_ha/<app>/`, registers a sidebar panel per app and the `custom:uno-app-card` card, and has an admin-only upload endpoint. |
| `MZikmund.HomeAssistant.Uno` | .NET library for your app: `IHomeAssistant` with live states, actions, events, raw websocket messages, host context and theme following. |
| `MZikmund.HomeAssistant.Uno.Build` | MSBuild targets: writes the app manifest on publish and deploys with `dotnet publish -p:HaDeploy=true`. |
| `samples/` | `LightsDemo` and `HouseStatus`, two small MVVM apps, and `Afterglow`, a showcase (below). |

### Afterglow

`samples/Afterglow` is a living portrait of your home: every room is a tile lit in the blended color and brightness of its lights (Skia, `SKCanvasElement`), with a one-line summary, attention chips (something open while heating, a light left on, a leak) and a room drawer with scoped controls. Bulk "turn off this room" is hold-to-confirm and only touches that room's lights. Drag the timeline at the bottom to rewind the whole house through the last 24 hours; Play replays the day at an hour per second.

As a card:

```yaml
type: custom:uno-app-card
app: afterglow
height: 460px
area: Kitchen                # one room: opens straight into it
areas: [Kitchen, Bedroom]    # or an include list (name or area_id)
exclude_areas: [Garage]
hours: 24                    # rewind window, 1-72
timeline: true
readonly: false              # true = wall display, no actions
columns: 2
```

Rooms come from the area registry (entity area, else device area, else "Other"); history from the recorder.

## Install the integration

**Marketplace / HACS:** add this repository as a custom repository (category *Integration*), install **Uno Platform Apps**, restart Home Assistant.

**Manually:** copy `custom_components/uno_ha` to `<config>/custom_components/uno_ha` and restart.

Then add it under *Settings → Devices & services → Add integration → Uno Platform Apps*.

## Build an app

```bash
dotnet new unoapp -o MyApp -platforms wasm -presentation mvvm
cd MyApp
dotnet add package MZikmund.HomeAssistant.Uno --prerelease
dotnet add package MZikmund.HomeAssistant.Uno.Build --prerelease
```

In `App.xaml.cs`:

```csharp
var ha = await HomeAssistant.InitializeAsync(new HomeAssistantOptions { FallBackToMock = true });
HomeAssistantTheme.Follow(ha, MainWindow); // HA dark mode + primary color -> your app
```

Then use it anywhere (or register it with `services.AddHomeAssistant()`):

```csharp
IHomeAssistant ha = HomeAssistant.Current;

EntityState? light = ha.GetState("light.kitchen");
ha.StateChanged += (_, e) => Console.WriteLine($"{e.EntityId}: {e.NewState?.State}");
using var sub = ha.SubscribeEntity("sensor.outside_temperature", s => Temperature = s?.State);

await ha.CallActionAsync("light", "turn_on", new { entity_id = "light.kitchen", brightness_pct = 50 });
await ha.TriggerAutomationAsync("automation.evening_lights");
await ha.RunScriptAsync("script.movie_time");
await using var events = await ha.SubscribeEventsAsync("call_service", e => Log(e.EventType));
JsonElement areas = await ha.SendMessageAsync(new { type = "config/area_registry/list" });

HostContext host = ha.Host; // Panel / Card / Standalone, user, language, theme, card config
string? room = host.GetConfigValue("room"); // custom keys from the card YAML
```

Optional MSBuild properties (all have defaults):

```xml
<HaAppName>my-app</HaAppName>             <!-- folder + URL: /uno_ha/apps/my-app/ -->
<HaAppIcon>mdi:lightbulb</HaAppIcon>      <!-- sidebar icon -->
<HaPanel>true</HaPanel>                   <!-- false = card only -->
<HaRequireAdmin>false</HaRequireAdmin>
<HaCardHeight>400px</HaCardHeight>
<HaKeepAlive>true</HaKeepAlive>           <!-- keep running off screen for an instant return -->
```

### Renderer

Samples use Uno's default **Skia** renderer. Uno's **WebGPU** backend (experimental) also works inside Home Assistant: add `WebGpu` to `UnoFeatures` and register `WebGpuBackend` before `SkiaBackend` on the host builder (Skia stays as the fallback). It costs roughly 11 MB more (brotli) per app, so it is opt-in.

## Deploy

**A. Copy the folder.** `dotnet publish -c Release` and copy `bin/Release/net10.0-browserwasm/publish/wwwroot` to `<config>/uno_ha/<app>/` (Samba, SSH, ...). Reload the integration.

**B. One command.** Create a long-lived access token for an **admin** user, then:

```bash
dotnet user-secrets set HomeAssistant:Url http://homeassistant.local:8123
dotnet user-secrets set HomeAssistant:Token <token>
dotnet publish -c Release -p:HaDeploy=true
```

(`UNO_HA_URL` / `UNO_HA_TOKEN` environment variables or `-p:HaUrl` / `-p:HaToken` work too.) The app appears in the sidebar right away; re-deploying replaces it in place.

## Use it on a dashboard

```yaml
type: custom:uno-app-card
app: lights-demo
height: 420px
# any other keys are passed to the app (HostContext.Config)
```

## Keep-alive and performance

When you navigate away from an app (sidebar, back button, another dashboard), the most recently used app is kept running off screen, so coming back is instant: no splash, state intact. While it is off screen the SDK pauses entity updates and resynchronizes when the app is shown again (`IHomeAssistant.IsVisible` / `VisibilityChanged` tell your app too; `HomeAssistantOptions.PauseWhenHidden = false` opts out).

- Needs `Element.moveBefore` (Chromium-based browsers and the Android companion app); elsewhere apps reload as before.
- Off by default on devices reporting less than 4 GB of memory. Per app: `HaKeepAlive=false`. Per browser: `localStorage.unoHaKeepAlive = "0"` (off) or a number of apps to keep.
- Content-hashed bundle files are served as immutable, so repeat loads only revalidate `index.html` and `uno-config.js`.

Measured on the Docker HA with `node tests/perf/measure.mjs` (desktop Chromium, real GPU, CPU % of one core):

| What's open | Browser memory | Browser CPU, idle | Browser CPU, 10 state changes/s* | HA CPU, 10 changes/s |
|---|---:|---:|---:|---:|
| HA page, no app | ~600 MB | ~4 % | ~1–4 % | ~1.1–1.3 % |
| 1 app, visible | ~1050 MB | ~1 % | 2 % / 47 % | ~1.1–1.4 % |
| 1 app, kept alive off screen | ~1050 MB | 0.1 % | 1.3 % / 0.4 % | ~1.1–1.4 % |
| 3 app cards visible | ~1550 MB | ~1.5 % | 1.5 % / 71 % | ~1.1–1.4 % |

\* first value: an entity the app doesn't show; second: a light it shows, toggled 10×/s so its switch animates nonstop (a deliberate worst case).

The cost is client memory (roughly 300–450 MB per running app); Home Assistant's own load depends on the number of state changes, not on how many apps are open.

## Developing outside Home Assistant

`HomeAssistant.InitializeAsync` picks a transport automatically:

1. inside an `uno_ha` panel or card: the HA frontend's connection,
2. otherwise a direct websocket using `HomeAssistantOptions.Url`/`AccessToken`. With the Build package, **Debug** builds pick up the same user-secrets / `UNO_HA_URL` / `UNO_HA_TOKEN` used for deploying and write them to `uno-ha.dev.json` next to the app, so `dotnet run` just works against your HA. That file never goes into a publish, and `HaDeploy` refuses to upload one. Set `HaDevConnection=false` to turn it off.
3. otherwise, with `FallBackToMock`, an in-memory demo house (`MockHassTransport`), handy for design work and tests.

## Security notes

- App bundles are served **without authentication** (like `/local/`), because iframes cannot send HA's bearer token. Don't put secrets in a bundle.
- Uploads (`POST /api/uno_ha/apps/<app>`) require an **admin** user. Archives are checked for path traversal and symlinks before anything is replaced.
- Inside HA the app acts with the permissions of the logged-in user.

## Repository development

```bash
node dev/scripts/onboard.mjs            # throwaway Docker HA on :8123 with random credentials (dev/.secrets, git-ignored)
sh tests/python/run.sh                  # integration tests (pytest, Python 3.14 in Docker)
dotnet test tests/MZikmund.HomeAssistant.Uno.Tests   # library tests (mock + live Docker HA)
cd tests/e2e && npm ci && npx playwright test        # panel/card/theme/deploy e2e against the Docker HA
```

The pre-commit hook (`git config core.hooksPath .githooks`) runs [gitleaks](https://github.com/gitleaks/gitleaks).

## License

MIT
