"""Offline entity mapping tests. Run with Python 3.10+."""
import ast
import asyncio
from enum import IntFlag
import json
from pathlib import Path
from types import SimpleNamespace

folder = Path(__file__).resolve().parents[1] / "custom_components" / "desklink"
for path in folder.rglob("*.json"):
    json.loads(path.read_text(encoding="utf-8-sig"))
for path in folder.glob("*.py"):
    ast.parse(path.read_text(encoding="utf-8-sig"))

class Feature(IntFlag):
    PLAY, PAUSE, NEXT_TRACK, PREVIOUS_TRACK = 1, 2, 4, 8
    VOLUME_SET, VOLUME_STEP, VOLUME_MUTE, STOP = 16, 32, 64, 128
    SELECT_SOURCE = 2048
    TURN_ON, TURN_OFF = 4096, 8192
    SEEK, SHUFFLE_SET, REPEAT_SET = 256, 512, 1024

class State(str):
    OFF = "off"

class DeskEntity:
    coordinator = SimpleNamespace(data={})
    async def send(self, path, body):
        self.sent = path, body

class ColorMode:
    RGB = "rgb"

def entity(file, name):
    source = (folder / file).read_text(encoding="utf-8-sig")
    env = dict(DeskEntity=DeskEntity, MediaPlayerEntity=object, LightEntity=object,
               State=State, Feature=Feature, TURN_ON_EVENT="desklink_turn_on_requested", ColorMode=ColorMode)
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

# Run the real coordinator update and player power methods with a fake network.
from unittest.mock import AsyncMock, Mock

class Offline(Exception):
    pass

class Unreachable(Offline):
    pass

class UpdateFailed(Exception):
    pass

code = (folder / "__init__.py").read_text(encoding="utf-8-sig")
ns = dict(DataUpdateCoordinator=object, Unreachable=Unreachable, Offline=Offline, UpdateFailed=UpdateFailed)
exec(code[code.index("class Coordinator("):code.index("class DeskEntity(")], ns)
coord = object.__new__(ns["Coordinator"])
coord.preference = SimpleNamespace(async_load=AsyncMock(return_value=None), async_save=AsyncMock())
coord.api = SimpleNamespace(request=AsyncMock(side_effect=Unreachable()))
asyncio.run(coord._async_setup())
player.coordinator = coord
player.available = True
player.registry_entry = SimpleNamespace(device_id="device1")
player.entity_id = "media_player.desklink"
player._context = object()
player.hass = SimpleNamespace(bus=SimpleNamespace(async_fire=Mock()))

def refresh():
    coord.data = asyncio.run(coord._async_update_data())
    player.value = coord.data["media"]

refresh()
assert player.state == "off"
assert player.supported_features == Feature.TURN_ON | Feature.TURN_OFF
assert "light" not in coord.data and "cpu" not in coord.data
asyncio.run(player.async_turn_on())
player.hass.bus.async_fire.assert_called_once_with(
    "desklink_turn_on_requested", {"device_id":"device1","entity_id":player.entity_id},
    context=player._context)
assert coord.api.request.call_count == 1
coord.api.request.side_effect = None
coord.api.request.return_value = {"media":{"state":"idle"}, "shutdown":True}
refresh()
assert player.state == "idle" and player.supported_features & Feature.TURN_OFF
asyncio.run(player.async_turn_off())
assert player.sent == ("media/shutdown", {"confirm":True})
coord.api.request.side_effect = Offline("invalid credentials")
try:
    refresh()
    raise AssertionError("Auth failure incorrectly treated as power off")
except UpdateFailed:
    pass
coord.api.request.side_effect = None
coord.api.request.return_value = {"media":None,"shutdown":False}
refresh()
coord.preference.async_save.assert_awaited_once_with({"enabled":False})
coord.api.request.side_effect = Unreachable()
refresh()
assert player.value is None and not player.supported_features

trigger_code = (folder / "device_trigger.py").read_text(encoding="utf-8-sig")
event = SimpleNamespace(TRIGGER_SCHEMA=lambda x:x, async_attach_trigger=AsyncMock())
triggers = dict(event=event, TURN_ON_EVENT="desklink_turn_on_requested")
exec(trigger_code[trigger_code.index("async def async_get_triggers"):], triggers)
config = asyncio.run(triggers["async_get_triggers"](player.hass,"device1"))[0]
asyncio.run(triggers["async_attach_trigger"](player.hass,config,None,{}))
labels = json.loads((folder / "translations/en.json").read_text(encoding="utf-8-sig"))
assert labels["device_automation"]["trigger_type"][config["type"]] == "Device is requested to turn on"
bound = event.async_attach_trigger.await_args.args[1]
assert bound["event_type"] == "desklink_turn_on_requested" and bound["event_data"] == {"device_id":"device1"}
print("Power, device trigger, offline startup, reconnect and auth error checks passed")
