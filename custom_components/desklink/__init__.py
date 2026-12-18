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
PLATFORMS = ["sensor", "light", "media_player", "select"]


class Offline(HomeAssistantError):
    """Local connection failed."""


class Unreachable(Offline):
    """No network response from DeskLink."""


class AccessDenied(Offline):
    """Pairing no longer valid."""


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
                if response.status == 409 and path == "media/shutdown":
                    raise HomeAssistantError("Shutdown was not scheduled. Check DeskLink notifications in Windows and close any notification preview.")
                if response.status == 409 and path == "display/profile":
                    raise HomeAssistantError("Could not apply display profile. Check connected monitors and the saved layout in DeskLink.")
                if response.status == 409 and path == "icue":
                    raise HomeAssistantError("Open iCUE, allow DeskLink SDK access and turn off Device Memory Mode, then retry")
                if response.status == 409 and path == "aura":
                    raise HomeAssistantError("Select Static, Single in Armoury Crate Aura Sync and check LightingService. DeskLink will retry automatically.")
                if response.status == 409 and path == "chroma":
                    raise HomeAssistantError("Check that Razer Chroma Apps is running and DeskLink is allowed, then retry")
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
        saved = await self.preference.async_load()
        self.media_enabled = saved.get("enabled", True) if saved else True

    async def _async_update_data(self):
        try:
            state = await self.api.request("state")
        except Unreachable:
            self.update_interval = timedelta(seconds=5)
            # A successful offline snapshot keeps the player and its device trigger
            # registered even if HA starts before Windows. Other entities lack data.
            return {"media": {"state": "off"} if self.media_enabled else None}
        except Offline as exc:
            raise UpdateFailed(str(exc)) from exc

        self.update_interval = timedelta(seconds=25 if "revision" in state else 5)
        enabled = state.get("shutdown", state.get("media") is not None)
        if enabled != self.media_enabled:
            self.media_enabled = enabled
            await self.preference.async_save({"enabled": enabled})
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
