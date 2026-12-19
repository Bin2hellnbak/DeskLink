"""Switches explicitly advertised and enabled by the PC."""
from homeassistant.components.switch import SwitchEntity
from homeassistant.exceptions import HomeAssistantError

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(entry, async_add_entities, "switch",
                                group="switches", discover=PcSwitch)


class PcSwitch(DeskEntity, SwitchEntity):
    @property
    def icon(self):
        return "mdi:" + self.coordinator.catalog.get("switch", {}).get(self.key, {}).get("icon", "toggle-switch")

    @property
    def value(self):
        c = self.coordinator
        if (c.online and self.key in c.catalog.get("switch", {})
                and c.exposure.get("switches", {}).get(self.key) is True):
            value = c.data.get("switches", {}).get(self.key)
            if isinstance(value, bool):
                return value
        return None

    @property
    def is_on(self):
        return self.value

    async def _set(self, enabled):
        if not self.available or self.value is None:
            raise HomeAssistantError("PC is offline or the switch is disabled")
        await self.send(f"switches/{self.key}", {"value": enabled})

    async def async_turn_on(self, **kwargs):
        await self._set(True)

    async def async_turn_off(self, **kwargs):
        await self._set(False)
