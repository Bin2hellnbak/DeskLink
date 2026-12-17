"""Choose the default Windows playback device."""
from homeassistant.components.select import SelectEntity

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    async_add_entities([AudioOutput(entry.runtime_data, "audio_output", "Audio output")])


class AudioOutput(DeskEntity, SelectEntity):
    _attr_icon = "mdi:speaker"

    @property
    def value(self):
        return (self.coordinator.data.get("media") or {}).get("sources") or None

    @property
    def options(self):
        return self.value or []

    @property
    def current_option(self):
        current = (self.coordinator.data.get("media") or {}).get("source")
        return current if current in self.options else None

    async def async_select_option(self, option):
        if option in self.options:
            await self.send("media/source", {"value": option})
