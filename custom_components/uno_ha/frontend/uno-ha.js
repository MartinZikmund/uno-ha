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
    this._toolbar = undefined;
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

  set hass(hass) {
    super.hass = hass;
    if (this._menuButton) {
      this._menuButton.hass = hass;
    }
  }

  get hass() {
    return super.hass;
  }

  set panel(panel) {
    this._panel = panel;
    this._mount(
      panel.config.url,
      ":host{height:100dvh;display:flex;flex-direction:column}" +
        ".toolbar{display:none;align-items:center;height:56px;padding:0 4px;box-sizing:border-box;" +
        "background:var(--app-header-background-color,var(--primary-color));color:var(--app-header-text-color,#fff);" +
        "font-size:20px;flex:none}" +
        ":host([narrow]) .toolbar{display:flex}iframe{flex:1;height:auto;min-height:0}",
    );
    if (!this._toolbar) {
      // HA does not draw a header for custom panels; on narrow screens the sidebar toggle is ours to show.
      this._toolbar = document.createElement("div");
      this._toolbar.className = "toolbar";
      this._menuButton = document.createElement("ha-menu-button");
      this._menuButton.hass = this.hass;
      const title = document.createElement("div");
      title.textContent = panel.title ?? "";
      title.style.marginLeft = "12px";
      this._toolbar.append(this._menuButton, title);
      this.shadowRoot.insertBefore(this._toolbar, this._iframe);
    }
  }

  set narrow(narrow) {
    this.toggleAttribute("narrow", !!narrow);
    if (this._menuButton) {
      this._menuButton.narrow = !!narrow;
    }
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

  setConfig(config) {
    if (!config?.app || !/^[a-z0-9][a-z0-9_-]{0,62}$/.test(config.app)) {
      throw new Error("uno-app-card: set `app` to the name of an installed app");
    }
    this._config = config;
    this._verified = undefined;
    this.style.height = "";
    const height = config.height ?? "400px";
    this._mount(`${APPS_URL}/${config.app}/`, `:host{height:${cssValue(height)}}ha-card{height:100%;overflow:hidden}`);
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
    if (apps && !apps.some((a) => a.name === app) && this._config?.app === app) {
      // Without this the HA service worker would show its own UI in the iframe.
      this._iframe?.remove();
      this._iframe = undefined;
      const card = this.shadowRoot.querySelector("ha-card") ?? this.shadowRoot;
      const alert = document.createElement("ha-alert");
      alert.setAttribute("alert-type", "error");
      alert.textContent = `Uno app "${app}" is not installed.`;
      card.replaceChildren(alert);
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
