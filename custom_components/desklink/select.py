"""Select a Windows audio output or a locally saved display layout."""
from homeassistant.components.select import SelectEntity

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    async_add_entities([
        AudioOutput(entry.runtime_data, "audio_output", "Audio output"),
        DisplayProfile(entry.runtime_data, "display_profile", "Display profile"),
    ])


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


class DisplayProfile(DeskEntity, SelectEntity):
    _attr_icon = "mdi:monitor-multiple"

    @property
    def profiles(self):
        return self.coordinator.data.get("displayProfile") or {}

    @property
    def value(self):
        return self.options if self.profiles.get("online") and self.options else None

    @property
    def options(self):
        return self.profiles.get("options") or []

    @property
    def current_option(self):
        current = self.profiles.get("current")
        return current if current in self.options else None

    async def async_select_option(self, option):
        if self.value and option in self.options:
            await self.send("display/profile", {"value": option})
