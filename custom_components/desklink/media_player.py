from homeassistant.components.media_player import (
    MediaPlayerEntity, MediaPlayerEntityFeature as Feature, MediaPlayerState as State,
)
from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    async_add_entities([Player(entry.runtime_data, "media", "Media player")])


class Player(DeskEntity, MediaPlayerEntity):
    @property
    def state(self):
        return State(self.value["state"]) if self.value else None

    @property
    def media_title(self):
        return (self.value or {}).get("title") or None

    @property
    def media_artist(self):
        return (self.value or {}).get("artist") or None

    @property
    def media_album_name(self):
        return (self.value or {}).get("album") or None

    @property
    def supported_features(self):
        flags = Feature(0)
        for key, feature in (
            ("play", Feature.PLAY), ("pause", Feature.PAUSE),
            ("next", Feature.NEXT_TRACK), ("previous", Feature.PREVIOUS_TRACK),
        ):
            if (self.value or {}).get(key):
                flags |= feature
        return flags

    async def async_media_play(self):
        await self.send("media/play", {})

    async def async_media_pause(self):
        await self.send("media/pause", {})

    async def async_media_next_track(self):
        await self.send("media/next", {})

    async def async_media_previous_track(self):
        await self.send("media/previous", {})
