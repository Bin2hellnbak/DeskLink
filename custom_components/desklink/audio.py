"""Fetch audio in HA. The PC never receives a media URL or HA credentials."""
import asyncio

import aiohttp
from yarl import URL

from homeassistant.components import media_source
from homeassistant.components.media_player.browse_media import async_process_play_media_url
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.network import is_hass_url

LIMIT = 32 * 1024 * 1024


async def fetch_audio(hass, entity_id, media_id):
    if media_source.is_media_source_id(media_id):
        item = await media_source.async_resolve_media(hass, media_id, entity_id)
        media_id = item.url
    if not media_id:
        raise HomeAssistantError("Choose a playable audio file")
    url = URL(media_id)
    if url.user is not None or url.fragment or (url.is_absolute() and url.scheme not in ("http", "https")):
        raise HomeAssistantError("Invalid media URL")
    if not url.is_absolute() or is_hass_url(hass, media_id):
        if not url.path.startswith(("/media/", "/local/", "/api/tts_proxy/", "/api/media_source/")):
            raise HomeAssistantError("Choose Home Assistant media or a TTS announcement")
        media_id = async_process_play_media_url(hass, media_id)
    elif not hass.config.is_allowed_external_url(media_id):
        raise HomeAssistantError("Add the trusted audio URL prefix to allowlist_external_urls in Home Assistant")
    if URL(media_id).scheme not in ("http", "https"):
        raise HomeAssistantError("Unsupported media address")
    session = async_get_clientsession(hass)
    try:
        async with session.get(media_id, allow_redirects=False, timeout=aiohttp.ClientTimeout(total=40)) as response:
            if response.status != 200:
                raise HomeAssistantError(f"Audio download failed (HTTP {response.status})")
            if (response.content_length or 0) > LIMIT:
                raise HomeAssistantError("Choose an audio file up to 32 MiB")
            data = bytearray()
            async for chunk in response.content.iter_chunked(65536):
                if len(data) + len(chunk) > LIMIT:
                    raise HomeAssistantError("Choose an audio file up to 32 MiB")
                data.extend(chunk)
    except (aiohttp.ClientError, asyncio.TimeoutError) as exc:
        raise HomeAssistantError("Could not download audio") from exc
    if not data:
        raise HomeAssistantError("The audio file was empty")
    return bytes(data)
