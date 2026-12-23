"""DeskLink local HTTPS client and shared state."""
import asyncio
from datetime import timedelta
import logging

import aiohttp
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.device_registry import DeviceInfo
from homeassistant.helpers import entity_registry as er
from homeassistant.helpers.storage import Store
from homeassistant.helpers.update_coordinator import CoordinatorEntity, DataUpdateCoordinator, UpdateFailed

TURN_ON_EVENT = "desklink_turn_on_requested"
PLATFORMS = ["sensor", "light", "media_player", "select", "button", "switch", "number"]


class Offline(HomeAssistantError):
    """Local connection failed."""


class Unreachable(Offline):
    """No network response from DeskLink."""


class AccessDenied(Offline):
    """Pairing no longer valid."""


class StoredByPc(HomeAssistantError):
    """DeskLink saved the command and will retry when the SDK is ready."""


class Api:
    def __init__(self, hass, data):
        self.session = async_get_clientsession(hass)
        fingerprint, self.token = data["key"].split(".")
        self.pin = aiohttp.Fingerprint(bytes.fromhex(fingerprint))
        self.url = f"https://{data['host']}:48526/v1/"

    async def request(self, path, body=None):
        try:
            binary = isinstance(body, bytes)
            timeout = 40 if binary else 20 if path.startswith("changes?") or path == "display/profile" else 5
            async with self.session.request(
                "GET" if body is None else "POST", self.url + path,
                ssl=self.pin, allow_redirects=False,
                data=body if binary else None, json=None if binary else body,
                headers={"Authorization": "Bearer " + self.token, "X-DeskLink-Aura": "1"},
                timeout=aiohttp.ClientTimeout(total=timeout),
            ) as response:
                if response.status == 401:
                    raise AccessDenied("Pair DeskLink again")
                if path.startswith("commands/custom/") and response.status != 204:
                    if response.status == 429:
                        raise HomeAssistantError("Wait a second before pressing this button again")
                    if response.status == 404:
                        raise HomeAssistantError("The command is disabled or deleted in DeskLink")
                    if response.status == 403:
                        raise HomeAssistantError("Check pairing and run DeskLink without administrator privileges")
                    raise HomeAssistantError("DeskLink could not start the command")
                if response.status == 409 and path.startswith("commands/"):
                    raise HomeAssistantError("Check DeskLink for a pending command or blocked notification")
                if response.status == 409 and path == "media/shutdown":
                    raise HomeAssistantError("Shutdown was not scheduled. Check DeskLink notifications in Windows and close any notification preview.")
                if response.status == 409 and path == "display/profile":
                    raise HomeAssistantError("Could not apply display profile. Check connected monitors and the saved layout in DeskLink.")
                if response.status == 409 and path == "rgb":
                    raise StoredByPc("Check the lighting driver status in SimpleSyncRGB")
                if response.status == 409 and path == "icue":
                    raise StoredByPc("Open iCUE, allow DeskLink SDK access and turn off Device Memory Mode, then retry")
                if response.status == 409 and path == "aura":
                    raise StoredByPc("Select Static, Single in Armoury Crate Aura Sync and check LightingService. DeskLink will retry automatically.")
                if response.status == 409 and path == "chroma":
                    raise StoredByPc("Check that Razer Chroma Apps is running and DeskLink is allowed, then retry")
                if path == "entities" and (response.content_length or 0) > 262144:
                    raise Offline("Oversized DeskLink catalog")
                if response.status == 204:
                    return None
                if response.status != 200:
                    raise Offline(f"DeskLink returned {response.status}")
                if path.startswith("media/artwork?"):
                    if response.content_type not in ("image/png", "image/jpeg") or not 0 < (response.content_length or 0) <= 2097152:
                        raise Offline("Invalid artwork")
                    return await response.read(), response.content_type
                return await response.json()
        except (aiohttp.ServerFingerprintMismatch, aiohttp.ClientSSLError) as exc:
            raise AccessDenied("DeskLink certificate verification failed") from exc
        except (aiohttp.ClientConnectionError, TimeoutError) as exc:
            raise Unreachable("DeskLink did not respond") from exc
        except (aiohttp.ClientError, ValueError) as exc:
            raise Offline("Cannot reach DeskLink securely") from exc


class Coordinator(DataUpdateCoordinator):
    def __init__(self, hass, entry):
        super().__init__(hass, logging.getLogger(__name__), name="DeskLink",
                         config_entry=entry, update_interval=timedelta(seconds=5),
                         always_update=False)
        self.api = Api(hass, entry.data)
        self.audio_lock = asyncio.Lock()
        self.uid = entry.unique_id
        self.preference = Store(hass, 1, f"desklink.{entry.entry_id}")
        self.media_enabled = True
        self.device = DeviceInfo(identifiers={("desklink", self.uid)}, name=entry.title,
                                 manufacturer="DeskLink", model="Windows PC")

    @staticmethod
    def _catalog(value):
        """Bound the optional descriptor format. Never interpret a supplied URL or path."""
        if not isinstance(value, dict) or value.get("version") != 1:
            return {}
        result = {"version": 1}
        for domain in ("sensor", "button", "switch", "number"):
            entries = value.get(domain, {})
            if not isinstance(entries, dict) or len(entries) > 256:
                return {}
            accepted = result[domain] = {}
            for key, item in entries.items():
                if (not isinstance(key, str) or not key.isascii() or not key.isidentifier()
                        or not key[0].isalpha() or key != key.lower() or len(key) > 64
                        or key.startswith("custom_") or not isinstance(item, dict)):
                    continue
                name = item.get("name")
                if not isinstance(name, str) or not name.strip() or not name.isprintable() or len(name) > 100:
                    continue
                desc = {"name": name}
                icon = item.get("icon")
                if isinstance(icon, str) and len(icon) <= 64 and icon.isascii() and icon.replace("-", "").isalnum():
                    desc["icon"] = icon
                if domain in ("sensor", "number"):
                    unit = item.get("unit")
                    if isinstance(unit, str) and 0 < len(unit) <= 24 and unit.isprintable():
                        desc["unit"] = unit
                if domain == "number":
                    low, high, step = (item.get(k) for k in ("min", "max", "step"))
                    if (not all(type(v) in (int, float) and -1e12 <= v <= 1e12
                                for v in (low, high, step))
                            or not 0 < step <= high - low or (high - low) / step > 1e9):
                        continue
                    desc.update(min=low, max=high, step=step)
                if domain == "sensor":
                    kind = item.get("deviceClass")
                    if isinstance(kind, str) and kind.isascii() and kind.isidentifier() and len(kind) <= 40:
                        desc["deviceClass"] = kind
                    desc["measurement"] = item.get("measurement") is True
                accepted[key] = desc
        return result

    async def _discover(self, tag):
        if tag == self.catalog_tag:
            return False
        if tag is None:
            # Older tray versions still use the original entity mappings.
            self.catalog, self.catalog_tag = {}, None
            return True
        if not isinstance(tag, str) or len(tag) != 64 or any(c not in "0123456789abcdef" for c in tag):
            return False
        try:
            definitions = self._catalog(await self.api.request("entities"))
        except (Offline, ValueError):
            return False
        if not definitions:
            return False
        self.catalog, self.catalog_tag = definitions, tag
        return True

    def platform(self, entry, add, domain, *specs, group=None, discover=None):
        """Change entity membership only for explicit PC settings, never on loss of connectivity."""
        previous = {}

        def sync():
            additions = []
            switches = self.exposure.get(group, {}) if group else self.exposure
            definitions = self.catalog.get(domain, {})
            declared = {key: (factory, name) for factory, key, name in specs}
            if discover is not None:
                for key, desc in definitions.items():
                    if domain == "sensor" and key in ("cpu", "memory", "uptime"):
                        continue
                    if key not in declared:
                        declared[key] = (discover, desc["name"])
            for key, (factory, name) in declared.items():
                flags = switches
                if domain == "button" and factory == discover:
                    flags = self.exposure.get("actions", {})
                if domain == "number" and key not in flags:
                    continue
                enabled = flags.get(key, group is None and domain != "button") is True
                if not enabled and not self.online:
                    continue
                if previous.get(key) == enabled:
                    continue
                previous[key] = enabled
                if enabled:
                    additions.append(factory(self, key, definitions.get(key, {}).get("name", name)))
                elif key in flags:
                    registry = er.async_get(self.hass)
                    entity_id = registry.async_get_entity_id(domain, "desklink", f"{self.uid}_{key}")
                    if entity_id and registry.async_get(entity_id).config_entry_id == entry.entry_id:
                        registry.async_remove(entity_id)
            if additions:
                add(additions)

        entry.async_on_unload(self.async_add_listener(sync))
        sync()

    async def listen(self):
        # The PC holds this request only until a change or a short heartbeat.
        while True:
            data = self.data or {}
            if "revision" not in data or not self.last_update_success:
                await asyncio.sleep(3)
                continue
            try:
                await self.api.request(f"changes?since={data['revision']}")
            except Offline:
                await asyncio.sleep(1)
            await asyncio.sleep(0.15)
            await self.async_refresh()

    async def _async_setup(self):
        saved = await self.preference.async_load() or {}
        self.media_enabled = saved.get("enabled", True)
        self.exposure = saved.get("exposure", {})
        self.catalog = self._catalog(saved.get("catalog"))
        # Earlier clients discarded numeric descriptors even for a current PC tag.
        if self.catalog and "number" not in saved["catalog"]:
            self.catalog_tag = None
        else:
            self.catalog_tag = saved.get("catalog_tag") if self.catalog else None
        self.rgb_lock = asyncio.Lock()
        self.rgb = saved.get("rgb", {})
        self.pending = saved.get("pending")
        self.online = False

    def _preferences(self):
        result = {"enabled": self.media_enabled}
        if self.catalog:
            result.update(catalog=self.catalog, catalog_tag=self.catalog_tag)
        if self.exposure:
            result["exposure"] = self.exposure
        if self.rgb:
            result["rgb"] = self.rgb
        if self.pending:
            result["pending"] = self.pending
        return result

    def _offline(self):
        data = {"media": {"state": "off"} if self.media_enabled else None}
        if self.exposure:
            data["exposure"] = self.exposure
        for key, value in self.rgb.items():
            data[key] = dict(value, enabled=False)
            if self.pending:
                if self.pending.get("release"):
                    if key != "light":
                        data[key]["controlled"] = False
                else:
                    if (key != "light" or self.exposure.get("follow_effects")) and "effect" in self.pending:
                        data[key]["effect"] = self.pending["effect"]
                    data[key].update(self.pending["color"], level=self.pending["brightness"],
                                     enabled=self.pending["state"] == "ON", controlled=key != "light")
        return data

    async def _send_rgb(self, targets, body, exposure=None):
        capabilities = self.exposure if exposure is None else exposure
        if targets and capabilities.get("rgb_effects"):
            targets = ["rgb"]
        results = await asyncio.gather(*(self.api.request(key, body) for key in targets),
                                       return_exceptions=True)
        return {key: result for key, result in zip(targets, results) if isinstance(result, Exception)}

    async def set_rgb(self, targets, body, fallback):
        async with self.rgb_lock:
            errors = await self._send_rgb(targets, body) if self.online else {}
            if not self.online or any(isinstance(e, Unreachable) for e in errors.values()):
                # Store a complete desired state, even for a brightness-only edit or OFF.
                # Only connection loss allows queuing. Never mask a pairing failure.
                if any(not isinstance(e, (Unreachable, StoredByPc)) for e in errors.values()):
                    return errors
                self.online = False
                self.pending = body if body.get("release") else {**fallback, **body}
                await self.preference.async_save(self._preferences())
                self.update_interval = timedelta(seconds=5)
                self.async_set_updated_data(self._offline())
                return {}
        await self.async_request_refresh()
        return errors

    async def _async_update_data(self):
        async with self.rgb_lock:
            return await self._refresh_pc()

    async def _refresh_pc(self):
        replay = bool(self.pending)
        try:
            state = await self.api.request("state?rgb=pending" if replay else "state")
            if replay:
                targets = [key for key in ("icue", "chroma", "aura", "light")
                           if state.get(key) is not None and not (key == "light" and (
                               self.pending.get("release") or (self.pending.get("state") == "ON"
                               and self.pending.get("effect") in ("cycle", "wave"))))]
                errors = await self._send_rgb(targets, self.pending, state.get("exposure", {}))
                for error in errors.values():
                    if not isinstance(error, StoredByPc):
                        raise error
                state = await self.api.request("state")
                self.pending = None
        except Unreachable:
            self.online = False
            self.update_interval = timedelta(seconds=5)
            return self._offline()
        except Offline as exc:
            self.update_interval = timedelta(seconds=5)
            raise UpdateFailed(str(exc)) from exc

        self.online = True
        self.update_interval = timedelta(seconds=25 if "revision" in state else 5)
        exposure = state.get("exposure", {})
        enabled = exposure.get("media", state.get("shutdown", state.get("media") is not None))
        rgb = {key: state[key] for key in ("icue", "chroma", "aura", "light") if state.get(key) is not None}
        if state.get("rgb_accent") and exposure.get("follow_effects"):
            for value in rgb.values():
                value["effect"] = "accent"
        discovered = await self._discover(state.get("catalog"))
        immediate = discovered or replay or enabled != self.media_enabled or rgb.keys() != self.rgb.keys() or exposure != self.exposure
        self.exposure = exposure
        changed = rgb != self.rgb
        self.media_enabled, self.rgb = enabled, rgb
        if immediate:
            await self.preference.async_save(self._preferences())
        elif changed:
            self.preference.async_delay_save(self._preferences, 5)
        # Notify platform listeners even when the first catalog request failed
        # and the state itself has not changed on a later successful retry.
        if self.catalog_tag:
            state = dict(state, loaded_catalog=self.catalog_tag)
        return state

class DeskEntity(CoordinatorEntity):
    _attr_has_entity_name = True

    def __init__(self, coordinator, key, name):
        super().__init__(coordinator)
        self._attr_device_info = coordinator.device
        self._attr_unique_id = f"{coordinator.uid}_{key}"
        self._attr_name = name
        self.key = key

    @property
    def value(self):
        return self.coordinator.data.get(self.key)

    @property
    def available(self):
        return super().available and self.value is not None

    async def send(self, path, body):
        await self.coordinator.api.request(path, body)
        await self.coordinator.async_request_refresh()


async def async_migrate_entry(hass, entry):
    """Retire the separate session picker now handled by the media player."""
    if entry.version != 2:
        return False
    if entry.minor_version < 3:
        registry = er.async_get(hass)
        for item in er.async_entries_for_config_entry(registry, entry.entry_id):
            if (item.platform == "desklink" and item.entity_id.startswith("select.")
                    and item.unique_id == f"{entry.unique_id}_session"):
                registry.async_remove(item.entity_id)
        hass.config_entries.async_update_entry(entry, minor_version=3)
    return True


async def async_setup_entry(hass, entry):
    coordinator = Coordinator(hass, entry)
    await coordinator.async_config_entry_first_refresh()
    entry.runtime_data = coordinator
    listener = entry.async_create_background_task(hass, coordinator.listen(), "DeskLink media updates")
    entry.async_on_unload(listener.cancel)
    entry.async_on_unload(entry.add_update_listener(_reload))
    await hass.config_entries.async_forward_entry_setups(entry, PLATFORMS)
    return True


async def _reload(hass, entry):
    await hass.config_entries.async_reload(entry.entry_id)


async def async_unload_entry(hass, entry):
    return await hass.config_entries.async_unload_platforms(entry, PLATFORMS)


async def async_remove_entry(hass, entry):
    await Store(hass, 1, f"desklink.{entry.entry_id}").async_remove()
