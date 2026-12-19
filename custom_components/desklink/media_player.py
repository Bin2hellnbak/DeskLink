from datetime import datetime
from dataclasses import replace
from urllib.parse import unquote, urlsplit
from homeassistant.core import callback
from homeassistant.exceptions import HomeAssistantError
from .playback import Queue

from homeassistant.components import media_source
from homeassistant.components.media_player import (
    MediaPlayerEntity, MediaPlayerEntityFeature as Feature, MediaPlayerState as State,
)
from . import DeskEntity, Offline, TURN_ON_EVENT
from .audio import fetch_audio


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(entry, async_add_entities, "media_player", (Player, "media", None))


class Player(DeskEntity, MediaPlayerEntity):
    async def async_added_to_hass(self):
        self.queue = Queue(self)
        await super().async_added_to_hass()
        self.hass.data.setdefault("desklink_players", set()).add(self)

    async def async_will_remove_from_hass(self):
        self.hass.data["desklink_players"].discard(self)
        await self.queue.leave(self, removing=True)
        await super().async_will_remove_from_hass()

    @callback
    def _handle_coordinator_update(self):
        self.queue.observe(self)
        super()._handle_coordinator_update()

    @property
    def playback(self):
        return self.coordinator.data.get("playback") or {}

    @property
    def local(self):
        return bool(self.playback.get("trackId") and
                    self.playback["trackId"] == self.queue.token and
                    (self.value or {}).get("selection") == "DeskLink")

    @property
    def group_members(self):
        if not hasattr(self, "queue") or len(self.queue.players) < 2:
            return None
        return [p.entity_id for p in self.queue.players]

    async def async_join_players(self, group_members):
        registry = {p.entity_id: p for p in self.hass.data["desklink_players"]}
        new = []
        for entity_id in dict.fromkeys(group_members):
            player = registry.get(entity_id)
            if player is None or not player.available or not player.playback:
                raise HomeAssistantError("Select online DeskLink players with media sharing enabled")
            if player not in self.queue.players:
                new.append(player)
        if new:
            await self.queue.join(new)

    async def async_unjoin_player(self):
        await self.queue.leave(self)

    @property
    def sound_mode_list(self):
        return ["Standard", "Night", "Speech focus"] if self.playback else None

    @property
    def sound_mode(self):
        return self.playback.get("mode")

    async def async_select_sound_mode(self, sound_mode):
        await self.send("media/mode", {"value": sound_mode})

    async def async_clear_playlist(self):
        async with self.queue.lock:
            self.queue.clear()

    @property
    def extra_state_attributes(self):
        if not self.playback or not hasattr(self, "queue"):
            return {}
        return {"queued_tracks": len(self.queue.pending)}

    async def async_search_media(self, query):
        root = query.media_content_id or "media-source://media_source"
        results = await media_source.async_search_media(self.hass, root, query)
        return replace(results, result=[
            item for item in results.result
            if item.can_expand or str(item.media_content_type).startswith("audio/")
        ])

    @property
    def state(self):
        return State(self.value["state"]) if self.value else None

    @property
    def media_title(self):
        if self.local and self.queue.item and self.queue.item.startswith(("media-source://", "/media/", "/local/")):
            title = unquote(urlsplit(self.queue.item).path.rsplit("/", 1)[-1])
            if title:
                return title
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
        # Home Assistant requires both flags for media_player.toggle.
        exposure = self.coordinator.data.get("exposure", {})
        if exposure.get("media") and not exposure.get("shutdown"):
            flags |= Feature.TURN_ON
        elif self.state == State.OFF or self.coordinator.data.get("shutdown"):
            flags |= Feature.TURN_ON | Feature.TURN_OFF
        if self.coordinator.data.get("audio") and self.value:
            flags |= Feature.PLAY_MEDIA | Feature.BROWSE_MEDIA | Feature.MEDIA_ANNOUNCE
            if self.playback:
                flags |= Feature.CLEAR_PLAYLIST | Feature.MEDIA_ENQUEUE | Feature.SELECT_SOUND_MODE | Feature.GROUPING
            if hasattr(Feature, "SEARCH_MEDIA") and hasattr(media_source, "async_search_media"):
                flags |= Feature.SEARCH_MEDIA
        if self.local:
            flags |= Feature.PREVIOUS_TRACK | Feature.NEXT_TRACK
        # HA gates media_play_pause on both bits, even for toggle-only players.
        if (self.value or {}).get("playPause"):
            flags |= Feature.PLAY | Feature.PAUSE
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
        return (self.value or {}).get("sessions") or []

    @property
    def source(self):
        media = self.value or {}
        selected = media.get("selection")
        if selected == "Automatic" and media.get("activeSession") in self.source_list:
            return media["activeSession"]
        return selected if selected in self.source_list else None

    async def async_browse_media(self, media_content_type=None, media_content_id=None):
        return await media_source.async_browse_media(
            self.hass, media_content_id,
            content_filter=lambda item: str(item.media_content_type).startswith("audio/"),
        )

    async def async_play_media(self, media_type, media_id, **kwargs):
        announce = bool(kwargs.get("announce")) or media_id.startswith("media-source://tts/") or "/api/tts_proxy/" in media_id
        if self.playback:
            await self.queue.submit(media_id, ("add" if kwargs.get("enqueue") is True else kwargs.get("enqueue") or "replace"), announce)
            return
        async with self.coordinator.audio_lock:
            data = await fetch_audio(self.hass, self.entity_id, media_id)
            await self.send("media/announce" if announce else "media/audio", data)

    async def async_turn_on(self):
        # Runs entirely in HA. No call to the powered-down PC.
        if not self.available or self.state != State.OFF:
            return
        data = {"entity_id": self.entity_id}
        if self.registry_entry and self.registry_entry.device_id:
            data["device_id"] = self.registry_entry.device_id
        self.hass.bus.async_fire(TURN_ON_EVENT, data, context=self._context)

    async def async_turn_off(self):
        if self.available and self.coordinator.data.get("shutdown"):
            await self.send("media/shutdown", {"confirm": True})

    async def async_select_source(self, source):
        if source in self.source_list:
            await self.send("media/session", {"value": source})

    async def async_media_play_pause(self):
        if (self.value or {}).get("playPause"):
            await self.send("media/play_pause", {})
        elif self.state == "playing":
            await self.async_media_pause()
        else:
            await self.async_media_play()

    async def async_media_play(self):
        if self.local:
            await self.queue.control("play")
            return
        await self.send("media/play", {})

    async def async_media_pause(self):
        if self.local:
            await self.queue.control("pause")
            return
        await self.send("media/pause", {})

    async def async_media_next_track(self):
        if self.local:
            await self.queue.advance()
            return
        await self.send("media/next", {})

    async def async_media_previous_track(self):
        if self.local:
            await self.queue.advance(previous=True)
            return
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
        if self.local:
            await self.queue.control("stop")
            return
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
        if self.local:
            await self.queue.control("seek", position=position)
            return
        await self.send("media/seek", {"value": position})

    async def async_set_shuffle(self, shuffle):
        await self.send("media/shuffle", {"value": shuffle})

    async def async_set_repeat(self, repeat):
        await self.send("media/repeat", {"value": repeat})
