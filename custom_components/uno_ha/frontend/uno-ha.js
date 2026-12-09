// Uno Platform Apps - host side. Defines <uno-app-panel> and <uno-app-card>.
// Both render the app in a same-origin iframe and hand it a host object via
// `iframe.unoHaHost`; the app's bridge reads it through `window.frameElement`.
//
// Keep-alive: an iframe's document dies as soon as the iframe leaves the DOM, so on every
// navigation the live iframes are moved (Element.moveBefore keeps them running) into an off-screen
// parking lot first. Hosts still on screen after HA re-renders take theirs back; a new host for the
// same app adopts a parked one instead of booting the app again.

const HOST_VERSION = 2;
const APPS_URL = "/uno_ha/apps";
const THEME_VARS = {
  primaryColor: "--primary-color",
  accentColor: "--accent-color",
  primaryBackgroundColor: "--primary-background-color",
  cardBackgroundColor: "--card-background-color",
  primaryTextColor: "--primary-text-color",
  secondaryTextColor: "--secondary-text-color",
};
const PARKED_GRACE_MS = 3000;

// What the app sees as `window.frameElement.unoHaHost`. Survives owner changes while parked.
class AppHost {
  constructor(owner) {
    this.version = HOST_VERSION;
    this._owner = owner;
    this._visible = true;
    this._contextListeners = new Set();
    this._visibilityListeners = new Set();
  }

  get kind() {
    return this._owner.hostKind;
  }

  get hass() {
    return this._owner.hass;
  }

  get config() {
    return this._owner.hostConfig;
  }

  context() {
    return this._owner.buildContext();
  }

  // Called whenever user, language or theme changes; returns an unsubscribe function.
  onContextChanged(listener) {
    this._contextListeners.add(listener);
    return () => this._contextListeners.delete(listener);
  }

  isVisible() {
    return this._visible;
  }

  onVisibilityChanged(listener) {
    this._visibilityListeners.add(listener);
    return () => this._visibilityListeners.delete(listener);
  }

  adopt(owner) {
    this._owner = owner;
    this.notifyContext();
  }

  setVisible(visible) {
    if (this._visible === visible) {
      return;
    }
    this._visible = visible;
    notify(this._visibilityListeners, visible);
  }

  notifyContext() {
    notify(this._contextListeners, this.context());
  }
}

function notify(listeners, value) {
  for (const listener of listeners) {
    try {
      listener(value);
    } catch (err) {
      console.error("uno_ha: host listener failed", err);
    }
  }
}

const KeepAlive = {
  hosts: new Set(), // connected <uno-app-*> elements
  parked: [], // { key, iframe, host, slot, parkedAt }
  _lot: undefined,
  _trimTimer: undefined,

  // How many off-screen apps to keep. 0 = off. localStorage "unoHaKeepAlive" overrides.
  limit() {
    if (typeof Element.prototype.moveBefore !== "function") {
      return 0;
    }
    const override = localStorage.getItem("unoHaKeepAlive");
    if (override !== null) {
      return Math.max(0, parseInt(override, 10) || 0);
    }
    return navigator.deviceMemory !== undefined && navigator.deviceMemory < 4 ? 0 : 1;
  },

  lot() {
    if (!this._lot?.isConnected) {
      this._lot = document.createElement("div");
      this._lot.id = "uno-ha-keep-alive";
      this._lot.setAttribute("aria-hidden", "true");
      this._lot.style.cssText =
        "position:fixed;left:0;top:0;width:0;height:0;overflow:visible;visibility:hidden;pointer-events:none;transform:translateX(-300vw)";
      document.body.appendChild(this._lot);
    }
    return this._lot;
  },

  // Moves every live iframe out of HA's way before the router tears hosts down.
  parkAll() {
    if (this.limit() === 0) {
      return;
    }
    for (const element of this.hosts) {
      element.park();
    }
    // HA renders the new route asynchronously; reclaim after it did.
    requestAnimationFrame(() => setTimeout(() => this.reclaim(), 0));
  },

  park(key, iframe, host) {
    const rect = iframe.getBoundingClientRect();
    const slot = document.createElement("div");
    slot.style.cssText = `position:absolute;left:0;top:0;width:${Math.max(rect.width, 1)}px;height:${Math.max(rect.height, 1)}px`;
    this.lot().appendChild(slot);
    slot.moveBefore(iframe, null);
    host.setVisible(false);
    this.parked.push({ key, iframe, host, slot, parkedAt: performance.now() });
    this.scheduleTrim();
  },

  take(key) {
    const index = this.parked.findIndex((entry) => entry.key === key);
    if (index < 0) {
      return undefined;
    }
    const [entry] = this.parked.splice(index, 1);
    return entry;
  },

  // HA keeps the old panel connected while it loads the next one, so "connected" is not enough:
  // only hosts that belong to the current route take their iframe back.
  reclaim() {
    const segment = routeSegment();
    for (const element of this.hosts) {
      if (element.isConnected && element.routeSegment === segment) {
        element.attach();
      }
    }
    this.scheduleTrim();
  },

  scheduleTrim() {
    clearTimeout(this._trimTimer);
    this._trimTimer = setTimeout(() => this.trim(), PARKED_GRACE_MS);
  },

  // Keeps the most recently parked apps up to the limit; the rest are shut down.
  trim() {
    const keep = this.limit();
    this.parked.sort((a, b) => b.parkedAt - a.parkedAt);
    for (const entry of this.parked.splice(keep)) {
      entry.slot.remove();
    }
  },
};

window.addEventListener("location-changed", () => KeepAlive.parkAll(), { capture: true });
window.addEventListener("popstate", () => KeepAlive.parkAll(), { capture: true });

function routeSegment() {
  return location.pathname.split("/")[1] ?? "";
}

class UnoAppFrame extends HTMLElement {
  constructor() {
    super();
    this._hass = undefined;
    this._contextKey = "";
    this._iframe = undefined;
    this._host = undefined;
    this._appUrl = undefined;
    this.attachShadow({ mode: "open" });
    this._style = document.createElement("style");
    this.shadowRoot.appendChild(this._style);
    this._container = document.createElement(this.wrapInCard ? "ha-card" : "div");
    this._container.className = "frame";
    this.shadowRoot.appendChild(this._container);
  }

  get hostKind() {
    return "card";
  }

  get hostConfig() {
    return {};
  }

  get wrapInCard() {
    return false;
  }

  // Identifies interchangeable instances: same app, same surface, same config.
  get keepAliveKey() {
    return `${this.hostKind}|${this._appUrl}|${JSON.stringify(this.hostConfig)}`;
  }

  get keepAliveAllowed() {
    return true;
  }

  set hass(hass) {
    this._hass = hass;
    const key = contextKey(hass, this._theme());
    if (key !== this._contextKey) {
      this._contextKey = key;
      this._host?.notifyContext();
    }
  }

  get hass() {
    return this._hass;
  }

  // The first URL segment this host lives under (a panel's path, or a card's dashboard).
  get routeSegment() {
    return this._routeSegment;
  }

  connectedCallback() {
    this._routeSegment = routeSegment();
    KeepAlive.hosts.add(this);
    this.attach();
  }

  disconnectedCallback() {
    KeepAlive.hosts.delete(this);
  }

  _setApp(appUrl, styles) {
    this._style.textContent =
      `:host{display:block}${styles}` +
      ".frame{display:block;width:100%;height:100%}iframe{border:0;width:100%;height:100%;display:block;background:transparent}";
    if (this._appUrl === appUrl) {
      return;
    }
    this._appUrl = appUrl;
    this._iframe?.remove();
    this._iframe = undefined;
    this._host = undefined;
    if (this.isConnected) {
      this.attach();
    }
  }

  // Puts an iframe in place: our own (if it was parked), an adopted parked one, or a fresh one.
  attach() {
    if (!this._appUrl || (this._iframe && this._iframe.parentNode === this._container)) {
      return;
    }
    const entry = KeepAlive.take(this.keepAliveKey);
    if (entry) {
      this._container.moveBefore(entry.iframe, null);
      entry.slot.remove();
      this._iframe = entry.iframe;
      this._host = entry.host;
      this._host.adopt(this);
      this._host.setVisible(true);
      return;
    }
    const iframe = document.createElement("iframe");
    iframe.title = "Uno Platform app";
    iframe.setAttribute("allow", "fullscreen; clipboard-read; clipboard-write");
    this._host = new AppHost(this);
    iframe.unoHaHost = this._host;
    iframe.src = this._appUrl;
    this._container.appendChild(iframe);
    this._iframe = iframe;
  }

  park() {
    if (!this._iframe?.isConnected || !this.keepAliveAllowed) {
      return;
    }
    KeepAlive.park(this.keepAliveKey, this._iframe, this._host);
    this._iframe = undefined;
    this._host = undefined;
  }

  _theme() {
    const style = getComputedStyle(this);
    const theme = { darkMode: !!this._hass?.themes?.darkMode, name: this._hass?.themes?.theme ?? null };
    for (const [key, cssVar] of Object.entries(THEME_VARS)) {
      theme[key] = style.getPropertyValue(cssVar).trim() || null;
    }
    return theme;
  }

  buildContext() {
    const hass = this._hass;
    return {
      kind: this.hostKind,
      config: this.hostConfig,
      user: hass?.user ? { id: hass.user.id, name: hass.user.name, isAdmin: hass.user.is_admin } : null,
      language: hass?.locale?.language ?? hass?.language ?? "en",
      theme: this._theme(),
    };
  }
}

function contextKey(hass, theme) {
  return JSON.stringify([hass?.user?.id, hass?.locale?.language ?? hass?.language, theme]);
}

class UnoAppPanel extends UnoAppFrame {
  constructor() {
    super();
    // HA does not draw a header for custom panels; on narrow screens the sidebar toggle is ours to show.
    this._toolbar = document.createElement("div");
    this._toolbar.className = "toolbar";
    this._menuButton = document.createElement("ha-menu-button");
    this._title = document.createElement("div");
    this._title.style.marginLeft = "12px";
    this._toolbar.append(this._menuButton, this._title);
    this.shadowRoot.insertBefore(this._toolbar, this._container);
  }

  get hostKind() {
    return "panel";
  }

  get hostConfig() {
    return this._panel?.config ?? {};
  }

  get keepAliveAllowed() {
    return this._panel?.config?.keep_alive !== false;
  }

  get routeSegment() {
    return this._panel?.url_path ?? super.routeSegment;
  }

  set hass(hass) {
    super.hass = hass;
    this._menuButton.hass = hass;
  }

  get hass() {
    return super.hass;
  }

  set panel(panel) {
    this._panel = panel;
    this._title.textContent = panel.title ?? "";
    this._setApp(
      panel.config.url,
      ":host{height:100dvh;display:flex;flex-direction:column}" +
        ".toolbar{display:none;align-items:center;height:56px;padding:0 4px;box-sizing:border-box;" +
        "background:var(--app-header-background-color,var(--primary-color));color:var(--app-header-text-color,#fff);" +
        "font-size:20px;flex:none}" +
        ":host([narrow]) .toolbar{display:flex}.frame{flex:1;min-height:0}",
    );
  }

  set narrow(narrow) {
    this.toggleAttribute("narrow", !!narrow);
    this._menuButton.narrow = !!narrow;
  }

  set route(_) {}
}

class UnoAppCard extends UnoAppFrame {
  static getConfigForm() {
    return {
      schema: [
        { name: "app", required: true, selector: { text: {} } },
        { name: "height", selector: { text: {} } },
      ],
    };
  }

  static async getStubConfig(hass) {
    const apps = hass ? await hass.callWS({ type: "uno_ha/apps" }).catch(() => []) : [];
    return { app: apps[0]?.name ?? "my-app" };
  }

  get hostConfig() {
    return this._config ?? {};
  }

  get wrapInCard() {
    return true;
  }

  get keepAliveAllowed() {
    return this._appInfo?.keep_alive !== false;
  }

  setConfig(config) {
    if (!config?.app || !/^[a-z0-9][a-z0-9_-]{0,62}$/.test(config.app)) {
      throw new Error("uno-app-card: set `app` to the name of an installed app");
    }
    this._config = config;
    this._verified = undefined;
    this._appInfo = undefined;
    this.style.height = "";
    const height = config.height ?? "400px";
    this._setApp(`${APPS_URL}/${config.app}/`, `:host{height:${cssValue(height)}}ha-card{height:100%;overflow:hidden}`);
  }

  set hass(hass) {
    super.hass = hass;
    this._verifyApp();
  }

  get hass() {
    return super.hass;
  }

  async _verifyApp() {
    const app = this._config?.app;
    if (!this.hass || !app || this._verified === app) {
      return;
    }
    this._verified = app;
    const apps = await this.hass.callWS({ type: "uno_ha/apps" }).catch(() => null);
    if (!apps || this._config?.app !== app) {
      return;
    }
    this._appInfo = apps.find((a) => a.name === app);
    if (!this._appInfo) {
      // Without this the HA service worker would show its own UI in the iframe.
      this._iframe?.remove();
      this._iframe = undefined;
      this._appUrl = undefined;
      const alert = document.createElement("ha-alert");
      alert.setAttribute("alert-type", "error");
      alert.textContent = `Uno app "${app}" is not installed.`;
      this._container.replaceChildren(alert);
      this.style.height = "auto";
    }
  }

  getCardSize() {
    return Math.max(1, Math.round(parseInt(this._config?.height ?? "400", 10) / 50));
  }

  getGridOptions() {
    return { columns: 12, rows: this.getCardSize(), min_rows: 2 };
  }
}

function cssValue(value) {
  return String(value).replace(/[;{}<>]/g, "");
}

if (!customElements.get("uno-app-panel")) {
  customElements.define("uno-app-panel", UnoAppPanel);
}
if (!customElements.get("uno-app-card")) {
  customElements.define("uno-app-card", UnoAppCard);
  window.customCards = window.customCards || [];
  window.customCards.push({
    type: "uno-app-card",
    name: "Uno Platform app",
    description: "Shows an installed Uno Platform WebAssembly app.",
    documentationURL: "https://github.com/MartinZikmund/uno-ha",
  });
}
