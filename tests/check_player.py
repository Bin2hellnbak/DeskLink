"""Offline entity mapping tests. Run with Python 3.10+."""
import ast
import asyncio
from enum import IntFlag
import json
from pathlib import Path

folder = Path(__file__).resolve().parents[1] / "custom_components" / "desklink"
for path in folder.rglob("*.json"):
    json.loads(path.read_text(encoding="utf-8-sig"))
for path in folder.glob("*.py"):
    ast.parse(path.read_text(encoding="utf-8-sig"))

class Feature(IntFlag):
    PLAY, PAUSE, NEXT_TRACK, PREVIOUS_TRACK = 1, 2, 4, 8
    VOLUME_SET, VOLUME_STEP, VOLUME_MUTE, STOP = 16, 32, 64, 128
    SELECT_SOURCE = 2048
    SEEK, SHUFFLE_SET, REPEAT_SET = 256, 512, 1024

class DeskEntity:
    async def send(self, path, body):
        self.sent = path, body

class ColorMode:
    RGB = "rgb"

def entity(file, name):
    source = (folder / file).read_text(encoding="utf-8-sig")
    env = dict(DeskEntity=DeskEntity, MediaPlayerEntity=object, LightEntity=object,
               State=str, Feature=Feature, ColorMode=ColorMode)
    exec(source[source.index("class " + name):], env)
    return env[name]()

player = entity("media_player.py", "Player")
player.value = {"state":"playing","title":"Demo","pause":True}
assert player.state == "playing" and player.media_title == "Demo"
assert player.supported_features == Feature.PAUSE
asyncio.run(player.async_media_pause())
assert player.sent == ("media/pause", {})
player.value = {"state":"idle","volume":0.0,"muted":False}
assert player.volume_level == 0 and player.is_volume_muted is False
assert player.supported_features == Feature.VOLUME_SET | Feature.VOLUME_STEP | Feature.VOLUME_MUTE
asyncio.run(player.async_set_volume_level(0.24))
assert player.sent == ("media/volume", {"value":0.24})
asyncio.run(player.async_mute_volume(True))
assert player.sent == ("media/mute", {"value":True})
asyncio.run(player.async_volume_up())
assert player.sent == ("media/up", {})
asyncio.run(player.async_volume_down())
assert player.sent == ("media/down", {})
player.value = {"state":"playing","duration":120,"position":15,"seek":True,"canRepeat":True,"canShuffle":True}
assert player.media_duration == 120 and player.media_position == 15
assert player.supported_features == Feature.SEEK | Feature.REPEAT_SET | Feature.SHUFFLE_SET
asyncio.run(player.async_media_seek(40))
assert player.sent == ("media/seek", {"value":40})
asyncio.run(player.async_set_repeat("all"))
assert player.sent == ("media/repeat", {"value":"all"})
asyncio.run(player.async_set_shuffle(False))
assert player.sent == ("media/shuffle", {"value":False})
player.value = {"state":"idle","source":"Headphones","sources":["Headphones","Speakers"]}
assert player.source == "Headphones" and player.source_list == ["Headphones","Speakers"]
assert player.supported_features == Feature.SELECT_SOURCE
asyncio.run(player.async_select_source("Speakers"))
assert player.sent == ("media/source", {"value":"Speakers"})
player.value = None
assert not player.source_list and not player.supported_features
assert player.state is None and player.media_title is None
light = entity("light.py", "Lighting")
light.value = {"enabled":True, "level":100, "r":10, "g":20, "b":30}
assert light.brightness == 255 and light.rgb_color == (10,20,30)
asyncio.run(light.async_turn_on(brightness=128, rgb_color=(1,2,3)))
assert light.sent == ("light", {"state":"ON","brightness":50,"color":{"r":1,"g":2,"b":3}})
print("Integration syntax, playback, disable and light mappings passed")
