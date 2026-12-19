"""Select a Windows audio output or a locally saved display layout."""
from homeassistant.components.select import SelectEntity

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(entry, async_add_entities, "select",
                                (AudioOutput, "audio_output", "Audio output"),
                                (DisplayProfile, "display_profile", "Display profile"))


class AudioOutput(DeskEntity, SelectEntity):
    _attr_icon = "mdi:speaker"

    @property
    def output(self):
        data = self.coordinator.data
        return data.get("audioOutput") or data.get("media") or {}

    @property
    def value(self):
        return self.output.get("sources") or None

    @property
    def options(self):
        return self.value or []

    @property
    def current_option(self):
        current = self.output.get("source")
        return current if current in self.options else None

    async def async_select_option(self, option):
        if option in self.options:
            path = "audio/output" if "exposure" in self.coordinator.data else "media/source"
            await self.send(path, {"value": option})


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
