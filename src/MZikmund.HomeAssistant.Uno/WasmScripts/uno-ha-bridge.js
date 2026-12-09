// App side of the uno_ha bridge. The host element (panel or card) puts `unoHaHost`
// on the iframe; this reads it and exposes a small API for [JSImport].
(function () {
  "use strict";

  function findHost() {
    try {
      return window.frameElement && window.frameElement.unoHaHost ? window.frameElement.unoHaHost : null;
    } catch {
      return null; // cross-origin parent
    }
  }

  const host = findHost();
  const subscriptions = new Map();
  let nextSubscription = 1;

  function describe(err) {
    if (err && err.code !== undefined) {
      return new Error(`${err.code}: ${err.message ?? ""}`);
    }
    return err instanceof Error ? err : new Error(String(err));
  }

  globalThis.UnoHaBridge = {
    isHosted: () => host !== null,

    getContext: () => (host ? JSON.stringify(host.context()) : null),

    onContextChanged: (callback) => {
      if (host) {
        host.onContextChanged((ctx) => callback(JSON.stringify(ctx)));
      }
    },

    // Hosts kept alive off screen report false (older hosts have no visibility API: always visible).
    isVisible: () => (host && typeof host.isVisible === "function" ? host.isVisible() : true),

    onVisibilityChanged: (callback) => {
      if (host && typeof host.onVisibilityChanged === "function") {
        host.onVisibilityChanged((visible) => callback(!!visible));
      }
    },

    sendCommand: async (json) => {
      try {
        const result = await host.hass.callWS(JSON.parse(json));
        return result === undefined ? "null" : JSON.stringify(result);
      } catch (err) {
        throw describe(err);
      }
    },

    subscribe: async (json, callback) => {
      try {
        const unsubscribe = await host.hass.connection.subscribeMessage(
          (event) => callback(JSON.stringify(event)),
          JSON.parse(json));
        const id = nextSubscription++;
        subscriptions.set(id, unsubscribe);
        return id;
      } catch (err) {
        throw describe(err);
      }
    },

    unsubscribe: async (id) => {
      const unsubscribe = subscriptions.get(id);
      subscriptions.delete(id);
      if (unsubscribe) {
        await unsubscribe();
      }
    },

    getDevConfig: async () => {
      try {
        const response = await fetch("./uno-ha.dev.json", { cache: "no-store" });
        return response.ok ? await response.text() : null;
      } catch {
        return null;
      }
    },
  };
})();
