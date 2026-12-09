// Uno Platform Apps - host side. Defines <uno-app-panel> and <uno-app-card>.
// Both render the app in a same-origin iframe and hand it a host object via
// `iframe.unoHaHost`; the app's bridge reads it through `window.frameElement`.

const HOST_VERSION = 1;
const APPS_URL = "/uno_ha/apps";
const THEME_VARS = {
  primaryColor: "--primary-color",
  accentColor: "--accent-color",
  primaryBackgroundColor: "--primary-background-color",
  cardBackgroundColor: "--card-background-color",
  primaryTextColor: "--primary-text-color",
  secondaryTextColor: "--secondary-text-color",
};

class UnoAppFrame extends HTMLElement {
  constructor() {
    super();
    this._listeners = new Set();
    this._hass = undefined;
    this._contextKey = "";
    this._iframe = undefined;
    this.attachShadow({ mode: "open" });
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

  set hass(hass) {
    this._hass = hass;
    const key = contextKey(hass, this._theme());
    if (key !== this._contextKey) {
      this._contextKey = key;
      for (const listener of this._listeners) {
        try {
          listener(this._context());
        } catch (err) {
          console.error("uno_ha: host listener failed", err);
        }
      }
    }
  }

  get hass() {
    return this._hass;
  }

  _mount(appUrl, styles) {
    if (this._iframe?.dataset.src === appUrl) {
      return;
    }
    const iframe = document.createElement("iframe");
    iframe.dataset.src = appUrl;
    iframe.title = "Uno Platform app";
    iframe.setAttribute("allow", "fullscreen; clipboard-read; clipboard-write");
    iframe.unoHaHost = this._createHost();
    iframe.src = appUrl;
    this.shadowRoot.innerHTML = `<style>:host{display:block}${styles}iframe{border:0;width:100%;height:100%;display:block;background:transparent}</style>`;
    const container = this.wrapInCard ? document.createElement("ha-card") : this.shadowRoot;
    if (container !== this.shadowRoot) {
      this.shadowRoot.appendChild(container);
    }
    container.appendChild(iframe);
    this._iframe = iframe;
  }

  _createHost() {
    const element = this;
    return {
      version: HOST_VERSION,
      get kind() {
        return element.hostKind;
      },
      get hass() {
        return element._hass;
      },
      get config() {
        return element.hostConfig;
      },
      context: () => element._context(),
      // Called whenever user, language or theme changes; returns an unsubscribe function.
      onContextChanged(listener) {
        element._listeners.add(listener);
        return () => element._listeners.delete(listener);
      },
    };
  }

  _theme() {
    const style = getComputedStyle(this);
    const theme = { darkMode: !!this._hass?.themes?.darkMode, name: this._hass?.themes?.theme ?? null };
    for (const [key, cssVar] of Object.entries(THEME_VARS)) {
      theme[key] = style.getPropertyValue(cssVar).trim() || null;
    }
    return theme;
  }

  _context() {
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
  get hostKind() {
    return "panel";
  }

  get hostConfig() {
    return this._panel?.config ?? {};
  }

  set panel(panel) {
    this._panel = panel;
    this._mount(panel.config.url, ":host{height:100%}");
  }

  set narrow(_) {}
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

  setConfig(config) {
    if (!config?.app || !/^[a-z0-9][a-z0-9_-]{0,62}$/.test(config.app)) {
      throw new Error("uno-app-card: set `app` to the name of an installed app");
    }
    this._config = config;
    const height = config.height ?? "400px";
    this._mount(`${APPS_URL}/${config.app}/`, `:host{height:${cssValue(height)}}ha-card{height:100%;overflow:hidden}`);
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
