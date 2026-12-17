from datetime import datetime

from homeassistant.components.media_player import (
    MediaPlayerEntity, MediaPlayerEntityFeature as Feature, MediaPlayerState as State,
)
from . import DeskEntity, Offline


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
        if self.source_list:
            flags |= Feature.SELECT_SOURCE
        if self.volume_level is not None:
            flags |= Feature.VOLUME_SET | Feature.VOLUME_STEP | Feature.VOLUME_MUTE
        for key, feature in (
            ("seek", Feature.SEEK), ("canShuffle", Feature.SHUFFLE_SET),
            ("canRepeat", Feature.REPEAT_SET), ("stop", Feature.STOP), ("play", Feature.PLAY), ("pause", Feature.PAUSE),
            ("next", Feature.NEXT_TRACK), ("previous", Feature.PREVIOUS_TRACK),
        ):
            if (self.value or {}).get(key):
                flags |= feature
        return flags

    @property
    def source_list(self):
        return (self.value or {}).get("sources") or []

    @property
    def source(self):
        return (self.value or {}).get("source")

    async def async_select_source(self, source):
        await self.send("media/source", {"value": source})
    async def async_media_play(self):
        await self.send("media/play", {})

    async def async_media_pause(self):
        await self.send("media/pause", {})

    async def async_media_next_track(self):
        await self.send("media/next", {})

    async def async_media_previous_track(self):
        await self.send("media/previous", {})

    @property
    def volume_level(self):
        return (self.value or {}).get("volume")

    @property
    def is_volume_muted(self):
        return (self.value or {}).get("muted")

    async def async_set_volume_level(self, volume):
        await self.send("media/volume", {"value": volume})

    async def async_mute_volume(self, mute):
        await self.send("media/mute", {"value": mute})

    async def async_volume_up(self):
        await self.send("media/up", {})

    async def async_volume_down(self):
        await self.send("media/down", {})

    async def async_media_stop(self):
        await self.send("media/stop", {})

    @property
    def media_duration(self):
        return (self.value or {}).get("duration")

    @property
    def media_position(self):
        return (self.value or {}).get("position")

    @property
    def media_position_updated_at(self):
        stamp = (self.value or {}).get("updated")
        return datetime.fromisoformat(stamp) if stamp and self.media_position is not None else None

    @property
    def shuffle(self):
        return (self.value or {}).get("shuffle")

    @property
    def repeat(self):
        return (self.value or {}).get("repeat")

    @property
    def media_image_hash(self):
        return (self.value or {}).get("artwork")

    async def async_get_media_image(self):
        key = self.media_image_hash
        if not key or not self.available:
            return None, None
        try:
            return await self.coordinator.api.request(f"media/artwork?id={key}")
        except Offline:
            return None, None

    async def async_media_seek(self, position):
        await self.send("media/seek", {"value": position})

    async def async_set_shuffle(self, shuffle):
        await self.send("media/shuffle", {"value": shuffle})

    async def async_set_repeat(self, repeat):
        await self.send("media/repeat", {"value": repeat})
