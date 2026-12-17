"""Network checks with an in-process audio origin. Requires aiohttp."""
import asyncio
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import AsyncMock
import aiohttp
from aiohttp import web
from yarl import URL


class Error(Exception):
    pass


async def main():
    path = Path(__file__).resolve().parents[1] / "custom_components/desklink/audio.py"
    source = path.read_text(encoding="utf-8")
    received = []

    async def serve(request):
        received.append(request.path)
        assert "Authorization" not in request.headers
        if request.path.endswith("redirect"):
            raise web.HTTPFound("/local/unwanted")
        if request.path.endswith("huge"):
            return web.Response(body=b"*" * 1025)
        return web.Response(body=b"ID3audio")

    app = web.Application()
    app.router.add_get("/{path:.*}", serve)
    runner = web.AppRunner(app)
    await runner.setup()
    site = web.TCPSite(runner, "127.0.0.1", 0)
    await site.start()
    base = "http://127.0.0.1:" + str(runner.addresses[0][1])
    try:
        async with aiohttp.ClientSession() as session:
            media = SimpleNamespace(is_media_source_id=lambda url: url.startswith("media-source://"),
                async_resolve_media=AsyncMock(return_value=SimpleNamespace(url="/api/tts_proxy/test.mp3")))
            env = dict(aiohttp=aiohttp, asyncio=asyncio, URL=URL, HomeAssistantError=Error,
                       async_get_clientsession=lambda _: session, media_source=media,
                       is_hass_url=lambda _, url: url.startswith(base + "/"),
                       async_process_play_media_url=lambda _, url: str(URL(base).join(URL(url))))
            exec(source[source.index("LIMIT ="):], env)
            env["LIMIT"] = 1024
            hass = SimpleNamespace(config=SimpleNamespace(is_allowed_external_url=lambda _: False))
            async def get(url):
                return await env["fetch_audio"](hass, "media_player.test", url)
            assert await get("media-source://tts/demo") == b"ID3audio"
            assert await get(base + "/local/audio") == b"ID3audio"
            for url in ("/local/redirect", "/local/huge", "/api/config", "file:///local/test",
                        "https://example.com/test.mp3", "//other.example/local/test"):
                try:
                    await get(url)
                except Error:
                    continue
                raise AssertionError(url)
            assert received == ["/api/tts_proxy/test.mp3", "/local/audio", "/local/redirect", "/local/huge"]
    finally:
        await runner.cleanup()


asyncio.run(main())
print("Audio retrieval and origin, redirect, size and credential checks passed")
