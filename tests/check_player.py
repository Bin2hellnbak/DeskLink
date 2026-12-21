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
    PLAY_MEDIA, BROWSE_MEDIA, MEDIA_ANNOUNCE = 16384, 32768, 65536
    CLEAR_PLAYLIST, MEDIA_ENQUEUE, SELECT_SOUND_MODE, GROUPING, SEARCH_MEDIA = 131072,262144,524288,1048576,2097152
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
    env = dict(LightEntityFeature=SimpleNamespace(EFFECT=4), callback=lambda f:f, media_source=SimpleNamespace(), DeskEntity=DeskEntity, SelectEntity=object, MediaPlayerEntity=object, LightEntity=object,
               State=State, Feature=Feature, TURN_ON_EVENT="desklink_turn_on_requested", ColorMode=ColorMode)
    exec(source[source.index("class " + name):], env)
    return env[name]()

player = entity("media_player.py", "Player")
player.value = {"state":"playing","title":"Demo","pause":True}
assert player.state == "playing" and player.media_title == "Demo"
assert player.supported_features == Feature.PAUSE
asyncio.run(player.async_media_play_pause())
assert player.sent == ("media/pause", {})
for status in ("idle", "playing", "paused"):
    player.value = {"state": status, "playPause": True}
    assert player.supported_features == Feature.PLAY | Feature.PAUSE
    asyncio.run(player.async_media_play_pause())
    assert player.sent == ("media/play_pause", {})
player.value = {"state":"paused","play":True}
asyncio.run(player.async_media_play_pause())
assert player.sent == ("media/play", {})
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
player.value = {"state":"idle","source":"Headphones","sources":["Headphones","Speakers"],
                "sessions":["Automatic","Music","Browser"],"selection":"Automatic","activeSession":"Music"}
assert player.source == "Music" and player.source_list == ["Automatic","Music","Browser"]
assert player.supported_features == Feature.SELECT_SOURCE
asyncio.run(player.async_select_source("Browser"))
assert player.sent == ("media/session", {"value":"Browser"})
player.value.update(selection="Browser",activeSession="Music")
assert player.source == "Browser"
player.value.update(selection="Automatic",activeSession="Browser")
assert player.source == "Browser"
player.value.update(sessions=["Automatic"],activeSession=None)
assert player.source == "Automatic" and player.source_list == ["Automatic"]
asyncio.run(player.async_select_source("Automatic"))
assert player.sent == ("media/session", {"value":"Automatic"})
player.value = None
assert not player.source_list and not player.supported_features
assert player.state is None and player.media_title is None
print("Integration syntax, playback and disable mappings passed")
import runpy
runpy.run_path(str(folder.parents[1] / "tests/check_rgb.py"))

# Run the real coordinator update and player power methods with a fake network.
from unittest.mock import AsyncMock, Mock

class Offline(Exception):
    pass

class Unreachable(Offline):
    pass

class UpdateFailed(Exception):
    pass

code = (folder / "__init__.py").read_text(encoding="utf-8-sig")
from datetime import timedelta
ns = dict(timedelta=timedelta, asyncio=asyncio, DataUpdateCoordinator=object, Unreachable=Unreachable, Offline=Offline, UpdateFailed=UpdateFailed)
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

# Verify the primary player display name, session picker, TTS routing and change listener.
audio_player = entity("media_player.py", "Player")
audio_player.hass = object()
audio_player.entity_id = "media_player.office"
audio_player.coordinator = SimpleNamespace(data={"audio": True}, audio_lock=asyncio.Lock())
audio_player.value = {"state":"idle"}
assert audio_player.supported_features == Feature.PLAY_MEDIA | Feature.BROWSE_MEDIA | Feature.MEDIA_ANNOUNCE
audio_player.async_play_media.__globals__["fetch_audio"] = AsyncMock(return_value=b"sound")
asyncio.run(audio_player.async_play_media("music", "/media/example.mp3"))
assert audio_player.sent == ("media/audio", b"sound")
asyncio.run(audio_player.async_play_media("music", "media-source://tts/cloud?message=test"))
assert audio_player.sent == ("media/announce", b"sound")
asyncio.run(audio_player.async_play_media("music", "/local/bell.wav", announce=True))
assert audio_player.sent == ("media/announce", b"sound")
source = (folder / "media_player.py").read_text(encoding="utf-8-sig")
coord.async_add_listener = Mock()
registry = dict(Player=lambda *args: args)
exec(source[source.index("async def async_setup_entry"):source.index("class Player")], registry)
entities = []
asyncio.run(registry["async_setup_entry"](None, SimpleNamespace(runtime_data=coord, async_on_unload=Mock()), entities.extend))
assert entities == [(coord, "media", None)]
picker = entity("select.py", "AudioOutput")
picker.coordinator = SimpleNamespace(data={"media":{"sessions":["Automatic","Music"],"selection":"Automatic",
                                                   "sources":["Headphones","Speakers"],"source":"Headphones"}})
assert picker.options == ["Headphones","Speakers"] and picker.current_option == "Headphones"
asyncio.run(picker.async_select_option("Speakers"))
assert picker.sent == ("media/source", {"value":"Speakers"})
picker.coordinator.data["media"].update(sources=["Speakers"],source="Speakers")
assert picker.options == ["Speakers"] and picker.current_option == "Speakers"
picker.coordinator.data = {}
assert picker.value is None and picker.options == [] and picker.current_option is None
source = (folder / "select.py").read_text(encoding="utf-8-sig")
registry = dict(AudioOutput=lambda *args: args, DisplayProfile=lambda *args: args)
exec(source[source.index("async def async_setup_entry"):source.index("class AudioOutput")], registry)
entities = []
asyncio.run(registry["async_setup_entry"](None, SimpleNamespace(runtime_data=coord, async_on_unload=Mock()), entities.extend))
assert entities == [(coord, "audio_output", "Audio output"), (coord, "display_profile", "Display profile")]
profile = entity("select.py", "DisplayProfile")
profile.coordinator = SimpleNamespace(data={})
assert profile.value is None and not profile.options
display = {"options":["Desk","TV"],"current":"Desk","online":True}
profile.coordinator.data["displayProfile"] = display
assert profile.current_option == "Desk"
display["current"] = None
assert profile.current_option is None and profile.value
asyncio.run(profile.async_select_option("TV"))
assert profile.sent == ("display/profile", {"value":"TV"})
display.update(options=["Desk"],current="Desk")
assert profile.options == ["Desk"] and profile.current_option == "Desk"
display["online"] = False
assert profile.value is None
coord.data = {"revision": 4}
coord.last_update_success = True
coord.api.request = AsyncMock(return_value=None)
coord.async_refresh = AsyncMock(side_effect=asyncio.CancelledError)
try:
    asyncio.run(coord.listen())
except asyncio.CancelledError:
    pass
coord.api.request.assert_awaited_once_with("changes?since=4")
coord.async_refresh.assert_awaited_once()
# Switches change membership without a config reload or a playback session.
coord.online = True
coord.uid = "pc"
coord.hass = object()
coord.exposure = {"media": True, "shutdown": False, "sleep": False, "restart": False}
coord.data = {"exposure": coord.exposure, "shutdown": False}
player.value = {"state": "idle"}
assert player.supported_features & Feature.TURN_ON
assert not player.supported_features & Feature.TURN_OFF
listeners, buttons = [], []
coord.async_add_listener = listeners.append
entry = SimpleNamespace(entry_id="one", runtime_data=coord, async_on_unload=Mock())
reg = SimpleNamespace(async_get_entity_id=lambda domain, platform, uid: "button.restart" if uid=="pc_restart" else None,
                      async_get=lambda entity_id: SimpleNamespace(config_entry_id=entry.entry_id), async_remove=Mock())
ns["er"] = SimpleNamespace(async_get=lambda hass: reg)

class ButtonBase:
    available = True
    def __init__(self, coordinator, key, name):
        self.coordinator, self.key, self._attr_name = coordinator, key, name

source = (folder / "button.py").read_text(encoding="utf-8-sig")
env = dict(DeskEntity=ButtonBase, ButtonEntity=object, HomeAssistantError=RuntimeError)
exec(source[source.index("async def async_setup_entry"):], env)
asyncio.run(env["async_setup_entry"](None, entry, buttons.extend))
assert not buttons
reg.async_remove.reset_mock()
coord.exposure.update(media=False, restart=True)
listeners[0]()
listeners[0]()
assert len(buttons)==1
coord.api.request.reset_mock()
asyncio.run(buttons[0].async_press())
coord.api.request.assert_awaited_once_with("commands/restart", {"confirm":True})
coord.online = False
listeners[0]()
reg.async_remove.assert_not_called()
assert buttons[0].value is None
coord.online = True
coord.exposure["restart"] = False
listeners[0]()
reg.async_remove.assert_called_once_with("button.restart")
try:
    asyncio.run(buttons[0].async_press())
except RuntimeError:
    pass
else:
    raise AssertionError("Disabled button sent a command")
coord.api.request.assert_awaited_once()
coord.exposure["lock"] = True
listeners[0]()
assert buttons[-1].key == "lock"
asyncio.run(buttons[-1].async_press())
coord.api.request.assert_awaited_with("commands/lock", {"confirm":True})
# Native command buttons have stable IDs on rename and are never queued offline.
env["er"] = SimpleNamespace(async_get=lambda hass: reg, async_entries_for_config_entry=lambda registry, key: [])
reg.async_update_entity = Mock()
reg.async_remove.reset_mock()
reg.async_get_entity_id = lambda domain, platform, uid: "button.example"
command_id = "af" * 16
coord.exposure["custom"] = {command_id: "Example"}
listeners[1]()
button = buttons[-1]
assert button.name == "Example"
asyncio.run(button.async_press())
coord.api.request.assert_awaited_with(f"commands/custom/{command_id}", {"confirm":True})
coord.exposure["custom"] = {command_id: "Renamed"}
listeners[1]()
assert buttons[-1] is button and button.name == "Renamed"
reg.async_update_entity.assert_called_once_with("button.example", original_name="Renamed")
coord.online = False
listeners[1]()
assert button.value is None
reg.async_remove.assert_not_called()
coord.online = True
coord.exposure["custom"] = {}
listeners[1]()
reg.async_remove.assert_called_once_with("button.example")
try:
    asyncio.run(button.async_press())
except RuntimeError:
    pass
else:
    raise AssertionError("Removed command ran")
print("Custom button press, rename, offline state and removal passed")

source = (folder / "sensor.py").read_text(encoding="utf-8-sig")
sensors = dict(SensorDeviceClass=SimpleNamespace(DURATION="duration", DATA_SIZE="data_size", DATA_RATE="data_rate",
                                                 FREQUENCY="frequency", BATTERY="battery", TEMPERATURE="temperature"),
               SensorStateClass=SimpleNamespace(MEASUREMENT="measurement"), DeskEntity=ButtonBase, SensorEntity=object)
exec(source[source.index("EXTRA ="):], sensors)
sensor_entities = []
coord.exposure = {}
asyncio.run(sensors["async_setup_entry"](None, entry, sensor_entities.extend))
assert len(sensor_entities) == 3
coord.exposure["sensors"] = {"accent_color":True, "download_rate":True, "idle_time":False}
coord.data = {"sensors":{"accent_color":"#0099EE", "download_rate":0}}
listeners[-1]()
assert len(sensor_entities) == 5
assert sensor_entities[3].native_value == "#0099EE" and sensor_entities[4].native_value == 0
assert sensor_entities[4]._attr_native_unit_of_measurement == "Mbit/s"
coord.data = {}
assert sensor_entities[3].value is None
print("Old client compatibility and optional sensor mapping passed")

# An app-only update advertises previously unknown keys. Exercise the same
# coordinator/platform listeners used by the integration without a live PC.
tag = "a" * 64
catalog = {
    "version": 1,
    "sensor": {"cpu": {"name": "CPU usage"},
               "demo_rate": {"name":"Sample rate", "icon":"speedometer", "unit":"Hz",
                             "deviceClass":"frequency", "measurement":True}},
    "switch": {"demo_switch":{"name":"Test switch"}},
    "button": {"demo_action":{"name":"Test action", "icon":"gesture-tap"},
               "../shutdown":{"name":"Invalid"}, "custom_bad":{"name":"Invalid"}},
}
coord.api.request = AsyncMock(return_value=catalog)
assert asyncio.run(coord._discover(tag))
assert not asyncio.run(coord._discover(tag))
coord.api.request.assert_awaited_once_with("entities")
assert list(coord.catalog["button"]) == ["demo_action"]
coord.exposure["sensors"]["demo_rate"] = True
coord.exposure.update(actions={"demo_action":True}, switches={"demo_switch":True})
coord.data = {"sensors":{"demo_rate":0}, "switches":{"demo_switch":False}}
sensor_sync = listeners[-1]
sensor_sync()
listeners[0]()
assert len(sensor_entities)==6 and sensor_entities[-1].key=="demo_rate"
assert sensor_entities[-1].native_value==0 and sensor_entities[-1]._attr_device_class=="frequency"
assert buttons[-1].key=="demo_action"
asyncio.run(buttons[-1].async_press())
coord.api.request.assert_awaited_with("actions/demo_action", {"confirm": True})
source = (folder / "switch.py").read_text(encoding="utf-8-sig")
switch_env = dict(DeskEntity=ButtonBase, SwitchEntity=object, HomeAssistantError=RuntimeError)
exec(source[source.index("async def async_setup_entry"):], switch_env)
toggles=[]
asyncio.run(switch_env["async_setup_entry"](None, entry, toggles.extend))
assert len(toggles)==1 and toggles[0].is_on is False
toggles[0].send=AsyncMock()
asyncio.run(toggles[0].async_turn_on())
toggles[0].send.assert_awaited_once_with("switches/demo_switch", {"value":True})
asyncio.run(toggles[0].async_turn_off())
toggles[0].send.assert_awaited_with("switches/demo_switch", {"value":False})
cached=coord._preferences()
coord.preference.async_load=AsyncMock(return_value=cached)
asyncio.run(coord._async_setup())
reg.async_remove.reset_mock()
for listener in listeners:
    listener()
assert coord.catalog_tag==tag and toggles[0].is_on is None and buttons[-1].value is None
reg.async_remove.assert_not_called()
try:
    asyncio.run(toggles[0].async_turn_on())
except RuntimeError:
    pass
else:
    raise AssertionError("Offline switch command accepted")
coord.online=True
coord.api.request=AsyncMock(side_effect=Unreachable())
assert not asyncio.run(coord._discover("b"*64))
assert coord.catalog_tag==tag and coord.catalog["switch"]
coord.api.request=AsyncMock(return_value={"version":99})
assert not asyncio.run(coord._discover("c"*64))
assert coord.catalog_tag==tag
assert asyncio.run(coord._discover(None))
assert not coord.catalog and toggles[0].is_on is None
assert len(sensor_entities)==6 and len(toggles)==1
# Replay the Windows API test's actual catalog and readings when available.
import os
import json
if fixture := os.getenv("DESKLINK_DISCOVERY_FIXTURE"):
    with open(fixture, encoding="utf-8") as stream:
        sample = json.load(stream)
    coord.api.request = AsyncMock(return_value={"version":1, "sensor":sample["sensor"]})
    assert asyncio.run(coord._discover("d"*64))
    coord.exposure["sensors"].update(dict.fromkeys(sample["hardware"], True))
    coord.data = {"sensors":sample["hardware"]}
    sensor_sync()
    sensor_sync()
    assert len(sensor_entities)==9
    for metric in sensor_entities[-3:]:
        temperature = metric.key.endswith("_temperature")
        assert metric.native_value == sample["hardware"][metric.key]
        assert metric._attr_native_unit_of_measurement == ("°C" if temperature else "%")
        assert metric._attr_device_class == ("temperature" if temperature else None)
        assert metric._attr_state_class == "measurement"
    print("Hardware sensor discovery passed", sample["hardware"])
print("App-only sensor, switch and button discovery, caching, invalid metadata, offline and downgrade passed")
print("Independent power buttons, revocation and entity changes passed")
print("Primary entity, session selection, audio, announcements and live updates passed")

source = (folder / "number.py").read_text(encoding="utf-8-sig")
numbers = dict(DeskEntity=ButtonBase, NumberEntity=object, NumberMode=SimpleNamespace(SLIDER="slider"), HomeAssistantError=RuntimeError)
exec(source[source.index("async def async_setup_entry"):], numbers)
fade_controls = []
coord.exposure = {}
coord.online = True
asyncio.run(numbers["async_setup_entry"](None, entry, fade_controls.extend))
assert not fade_controls
coord.exposure = {"numbers":{"fade_time":True}}
update_number = listeners[-1]
update_number()
update_number()
assert len(fade_controls)==1
fade = fade_controls[0]
fade.send = AsyncMock()
for seconds in [0, 0.05, 0.75, 1.25, 5]:
    coord.data = {"fade_time":round(seconds*1000)}
    assert fade.native_value == seconds
    asyncio.run(fade.async_set_native_value(seconds))
    fade.send.assert_awaited_with("fade", {"milliseconds":round(seconds*1000)})
for invalid in [-1, 0.012, 5.1, float("nan")]:
    try:
        asyncio.run(fade.async_set_native_value(invalid))
    except RuntimeError:
        pass
    else:
        raise AssertionError("Invalid fade time accepted")
coord.data = {}
assert fade.native_value is None
coord.exposure = {"numbers":{}}
update_number()
coord.exposure = {"numbers":{"fade_time":True}}
update_number()
assert len(fade_controls)==1
print("Fade time number discovery, bounds, seconds and reconnect passed")

assert fade._attr_name == "RGB effect fade time"
desc = dict(name="Test slider", unit="%", min=0, max=100, step=0.5)
coord.catalog = coord._catalog({"version":1, "number":{
    "test_slider":desc, "../invalid":desc, "zero":dict(desc,step=0),
    "bad":dict(desc,max=float("nan")), "bool":dict(desc,min=False),
    "fade_time":dict(desc,name="RGB effect fade time",unit="s",max=5,step=0.05)}})
assert set(coord.catalog["number"]) == {"test_slider","fade_time"}
coord.exposure["numbers"]["test_slider"] = True
update_number()
assert len(fade_controls)==2
slider = fade_controls[-1]
assert slider.native_step == .5 and slider.native_unit_of_measurement == "%"
coord.data = {"numbers":{"test_slider":12.5,"fade_time":0.75}}
assert slider.value == 12.5
slider.send = AsyncMock()
asyncio.run(slider.async_set_native_value(11.5))
slider.send.assert_awaited_once_with("numbers/test_slider", {"value":11.5})
for invalid in [True, -1, 100.5, 1.25, float("nan")]:
    try:
        asyncio.run(slider.async_set_native_value(invalid))
    except RuntimeError:
        pass
    else:
        raise AssertionError("Invalid slider value accepted")
new_controls = []
asyncio.run(numbers["async_setup_entry"](None, entry, new_controls.extend))
assert len(new_controls)==2 and new_controls[0].native_value==0.75
print("Dynamic numeric discovery and validation passed")
