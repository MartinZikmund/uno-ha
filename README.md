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
| `samples/` | `LightsDemo` and `HouseStatus`, two small MVVM apps. |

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
