"""Opt-in, local power commands. No playback session is necessary."""
from homeassistant.components.button import ButtonEntity
from homeassistant.exceptions import HomeAssistantError

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(entry, async_add_entities, "button",
                                (PowerButton, "shutdown", "Shutdown"),
                                (PowerButton, "restart", "Restart"),
                                (PowerButton, "sleep", "Sleep"),
                                (PowerButton, "lock", "Lock"))


class PowerButton(DeskEntity, ButtonEntity):
    _icons = {"shutdown": "mdi:power", "restart": "mdi:restart", "sleep": "mdi:power-sleep", "lock": "mdi:lock"}

    @property
    def icon(self):
        return self._icons[self.key]

    @property
    def value(self):
        if self.coordinator.online and self.coordinator.exposure.get(self.key):
            return True
        return None

    async def async_press(self):
        if not self.available or not self.value:
            raise HomeAssistantError("PC is offline or the command is disabled")
        await self.coordinator.api.request(f"commands/{self.key}", {"confirm": True})
