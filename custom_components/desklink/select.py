"""Choose the Windows media session independently from the audio output."""
from homeassistant.components.select import SelectEntity

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    async_add_entities([SessionPicker(entry.runtime_data, "session", "Media session")])


class SessionPicker(DeskEntity, SelectEntity):
    _attr_entity_registry_enabled_default = False
    _attr_icon = "mdi:application-play"

    @property
    def value(self):
        return (self.coordinator.data.get("media") or {}).get("selection")

    @property
    def options(self):
        return (self.coordinator.data.get("media") or {}).get("sessions", [])

    @property
    def current_option(self):
        return self.value

    async def async_select_option(self, option):
        if option in self.options:
            await self.send("media/session", {"value": option})
