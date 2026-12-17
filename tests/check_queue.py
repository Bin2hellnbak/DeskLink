"""Exercise queue logic and HA entity methods with two simulated DeskLink PCs."""
import asyncio
from dataclasses import dataclass, replace
from pathlib import Path
import time
from types import SimpleNamespace
from unittest.mock import AsyncMock, Mock
from urllib.parse import unquote, urlsplit
from uuid import uuid4

folder = Path(__file__).resolve().parents[1] / "custom_components" / "desklink"


class Error(Exception):
    pass


class Entity:
    available = True

    def __init__(self, name, hass, offset):
        self.entity_id = name
        self.hass = hass
        self.coordinator = SimpleNamespace(
            data={"audio": True, "playback": {"mode": "Standard"}},
            api=SimpleNamespace(request=self.request), async_refresh=AsyncMock())
        self.value = {"state": "idle"}
        self.async_write_ha_state = Mock()
        self.offset = offset
        self.log = []
        self.queue = Queue(self)
        self.fail = False

    async def request(self, path, body=None):
        self.log.append((path, body))
        if path == "media/clock":
            return {"ms": time.time()*1000 + self.offset}
        if path.startswith("media/prepare") and self.fail:
            raise Error("Cannot prepare")
        if path == "media/transport" and body["action"] == "start":
            self.playback.update(trackId=body["id"], ended=None)
            self.value.update(selection="DeskLink", state="playing")


@dataclass(frozen=True)
class Results:
    result: list


audio = SimpleNamespace(can_expand=False, media_content_type="audio/mpeg")
video = SimpleNamespace(can_expand=False, media_content_type="video/mp4")
search = AsyncMock(return_value=Results([audio,video]))
env = dict(State=str, asyncio=asyncio, time=time, uuid4=uuid4, HomeAssistantError=Error,
           fetch_audio=AsyncMock(return_value=b"sound"), replace=replace,
           media_source=SimpleNamespace(async_search_media=search),
           DeskEntity=Entity, MediaPlayerEntity=object, unquote=unquote, urlsplit=urlsplit,
           callback=lambda f:f)
for file, name in (("playback.py","Queue"),("media_player.py","Player")):
    text = (folder / file).read_text(encoding="utf-8-sig")
    exec(text[text.index("class "+name+":") if name=="Queue" else text.index("class Player("):],env)
Queue,Player=env["Queue"],env["Player"]


async def check():
    tasks = []
    hass = SimpleNamespace(data={}, async_create_task=lambda coro:tasks.append(asyncio.create_task(coro)))
    a,b = Player("media_player.a",hass,0),Player("media_player.b",hass,25000)
    hass.data["desklink_players"] = {a,b}
    query = SimpleNamespace(search_query="demo", media_content_id=None)
    assert (await a.async_search_media(query)).result == [audio]
    search.assert_awaited_once_with(hass,"media-source://media_source",query)
    await a.async_join_players([b.entity_id])
    assert b.group_members == [a.entity_id,b.entity_id]
    assert a.sound_mode_list == ["Standard","Night","Speech focus"]
    await a.async_play_media("music","/media/a.mp3")
    first = a.log[-1][1]
    assert first["action"]=="start" and first["id"]==b.log[-1][1]["id"]
    assert abs(b.log[-1][1]["at"]-first["at"]-25000)<10
    await a.async_play_media("music","/media/c.mp3",enqueue="add")
    await b.async_play_media("music","/media/b.mp3",enqueue="next")
    assert a.queue.pending==["/media/b.mp3","/media/c.mp3"]
    await b.async_media_next_track()
    assert a.media_title=="b.mp3"
    await a.async_media_previous_track()
    assert b.media_title=="a.mp3"
    await a.async_play_media("music","/media/d.mp3",enqueue="play")
    assert a.media_title=="d.mp3" and a.queue.pending==["/media/b.mp3","/media/c.mp3"]
    a.playback["ended"]=a.queue.token
    a.queue.observe(a)
    a.queue.observe(a)
    await asyncio.gather(*tasks)
    assert len(tasks)==1 and a.media_title=="b.mp3" and a.queue.pending==["/media/c.mp3"]
    await a.async_clear_playlist()
    assert a.queue.pending==a.queue.history==[] and b.media_title=="b.mp3"
    await b.async_media_play_pause()
    assert a.log[-1][1]["action"]==b.log[-1][1]["action"]=="pause"
    b.value["state"]="paused"
    await b.async_media_play_pause()
    assert a.log[-1][1]["action"]==b.log[-1][1]["action"]=="play"
    await b.async_media_pause()
    assert a.log[-1][1]["action"]=="pause"
    b.fail=True
    try:
        await a.async_play_media("music","/media/bad.mp3")
    except Error:
        pass
    else:
        raise AssertionError("Group preparation failure ignored")
    assert a.media_title=="b.mp3"
    await b.async_unjoin_player()
    assert a.group_members is None and b.group_members is None
    await a.async_play_media("music","/media/new.mp3",enqueue="replace")
    assert a.media_title=="new.mp3"
    await a.async_media_stop()
    assert not a.queue.token


asyncio.run(check())
print("Audio-only search, all queue modes, next/previous, auto-advance, clear, group timing and leave passed")
