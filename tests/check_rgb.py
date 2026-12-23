"""Exercise PC RGB migration, command fan-out and state with a fake HA registry."""
import asyncio
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import AsyncMock, Mock


class Error(Exception):
    pass


class Unreachable(Error):
    pass


class StoredByPc(Error):
    pass


from datetime import timedelta
code = (Path(__file__).resolve().parents[1] / "custom_components/desklink/__init__.py").read_text()
DataUpdateCoordinator = object
Offline = Error
UpdateFailed = RuntimeError
exec(code[code.index("class Coordinator("):code.index("class DeskEntity(")])


class DeskEntity:
    def __init__(self, coordinator, key, name):
        self.coordinator, self.key, self.name = coordinator, key, name


def row(key, domain="light"):
    return SimpleNamespace(unique_id=key, entity_id=f"{domain}.{key}", platform="desklink")


rows = [row("pc_light"), row("pc_icue"), row("pc_chroma"), row("other_icue"), row("pc_chroma", "sensor")]
registry = Mock()
er = SimpleNamespace(async_get=lambda hass: registry,
                     async_entries_for_config_entry=lambda reg, entry: rows)
source = (Path(__file__).resolve().parents[1] / "custom_components/desklink/light.py").read_text()
env = dict(asyncio=asyncio, er=er, DeskEntity=DeskEntity, LightEntity=object,
           LightEntityFeature=SimpleNamespace(EFFECT=4), ColorMode=SimpleNamespace(RGB="rgb"),
           HomeAssistantError=Error)
exec(source[source.index("async def async_setup_entry"):], env)


async def check():
    data = {}
    sent = {}

    async def request(key, body):
        sent[key] = body
        if key == "icue" and fail:
            raise Error("Offline")

    fail = False
    coordinator = object.__new__(Coordinator)
    coordinator.preference = SimpleNamespace(async_load=AsyncMock(return_value=None), async_save=AsyncMock())
    await coordinator._async_setup()
    coordinator.data, coordinator.uid, coordinator.online = data, "pc", True
    coordinator.api = SimpleNamespace(request=request)
    coordinator.async_request_refresh = AsyncMock()
    entities = []
    coordinator.async_add_listener = Mock()
    entry = SimpleNamespace(runtime_data=coordinator, entry_id="1", async_on_unload=Mock())
    await env["async_setup_entry"](None, entry, entities.extend)
    assert [c.args[0] for c in registry.async_remove.call_args_list] == ["light.pc_icue", "light.pc_chroma"]
    light, = entities
    assert light.name == "PC RGB" and light.key == "light" and light.value is None
    data["light"] = dict(enabled=True, level=100, r=10, g=20, b=30)
    assert light.brightness == 255 and light.rgb_color == (10,20,30) and not light.effect_list
    await light.async_turn_on(brightness=128)
    assert sent == {"light": {"state":"ON","brightness":50}}
    for key in ("icue","chroma","aura"):
        data[key] = dict(enabled=False, controlled=False, level=100, r=255, g=255, b=255)
    assert light.effect == "Vendor profile"
    await light.async_turn_on(brightness=128, rgb_color=(1,2,3))
    assert sent == dict.fromkeys(data, {"state":"ON","brightness":50,"color":{"r":1,"g":2,"b":3}})
    assert coordinator.async_request_refresh.await_count == 2
    data["icue"].update(enabled=True,controlled=True,r=42)
    assert light.is_on and light.rgb_color == (42,255,255) and light.effect == "Solid"
    await light.async_turn_off()
    assert sent == dict.fromkeys(data, {"state":"OFF"})
    sent.clear()
    await light.async_turn_on(effect="Vendor profile")
    assert sent == dict.fromkeys(("icue","chroma","aura"), {"release":True})
    del data["light"]
    sent.clear()
    fail = True
    try:
        await light.async_turn_on()
    except Error as exc:
        assert "Corsair iCUE" in str(exc)
    else:
        raise AssertionError("Missing SDK failure")
    assert sent["icue"] == sent["chroma"] and "light" not in sent

    coordinator.api.request = AsyncMock(return_value=dict(data, shutdown=True))
    await coordinator._async_update_data()
    coordinator.api.request.side_effect = Unreachable()
    coordinator.async_set_updated_data = lambda snapshot: setattr(coordinator, "data", snapshot)
    await light.async_turn_on(rgb_color=(20,30,40))
    assert light.is_on and light.rgb_color == (20,30,40)
    await light.async_turn_on(brightness=128)
    await light.async_turn_off()
    assert not light.is_on
    await light.async_turn_on(rgb_color=(8,9,10))
    saved = coordinator.preference.async_save.await_args.args[0]
    coordinator.preference.async_load.return_value = saved
    await coordinator._async_setup()
    coordinator.data = await coordinator._async_update_data()
    assert light.is_on and light.brightness == 128 and light.rgb_color == (8,9,10)
    assert coordinator.data["media"]["state"] == "off"
    coordinator.api.request.side_effect = Error("bad certificate")
    try:
        await coordinator._async_update_data()
        raise AssertionError("accepted invalid certificate")
    except UpdateFailed:
        assert coordinator.pending
    sent.clear()
    async def reconnect(key, body=None):
        if key.startswith("state"):
            return {"aura":data["aura"], "icue":data["icue"], "shutdown":True}
        sent[key] = body
        if key == "icue":
            raise StoredByPc()
    coordinator.api.request = reconnect
    await coordinator._async_update_data()
    assert sent == dict.fromkeys(("icue","aura"), {"state":"ON","color":{"r":8,"g":9,"b":10},"brightness":50})
    assert "pending" not in coordinator.preference.async_save.await_args.args[0]
    sent.clear()
    await coordinator._async_update_data()
    assert not sent

    coordinator.rgb = {k: dict(data[k], effect="solid") for k in ("aura", "icue")}
    coordinator.online = False
    coordinator.data = coordinator._offline()
    assert light.effect_list == ["Solid","Rainbow cycle","Rainbow wave","Vendor profile"]
    for name, mode in (("Rainbow cycle","cycle"), ("Rainbow wave","wave")):
        await light.async_turn_on(effect=name)
        await light.async_turn_on(brightness=100)
        assert light.effect == name and coordinator.pending["effect"] == mode
        await light.async_turn_off()
        assert not light.is_on and coordinator.pending["effect"] == mode
        await light.async_turn_on()
        assert light.effect == name
    await coordinator._async_update_data()
    assert sent["icue"]["effect"] == sent["aura"]["effect"] == "wave"
    coordinator.online = False
    await light.async_turn_on(rgb_color=(1,2,3))
    assert light.effect == "Solid"

    coordinator.exposure = {"rgb_effects":True,"follow_effects":True}
    assert light.effect_list == ["Solid","Rainbow cycle","Rainbow wave","Follow Windows accent colour","Follow monitor colour","Vendor profile"]
    for name, mode in (("Follow monitor colour","monitor"), ("Follow Windows accent colour","accent")):
        await light.async_turn_on(effect=name)
        await light.async_turn_on(brightness=160)
        assert light.effect == name and coordinator.pending["effect"] == mode
        await light.async_turn_off()
        assert light.effect == name and not light.is_on
        await light.async_turn_on()
        assert light.is_on and light.effect == name
    sent.clear()
    async def modern(key, body=None):
        if key.startswith("state"):
            return {"icue":dict(data["icue"],effect="solid"),"exposure":coordinator.exposure,"rgb_accent":True}
        sent[key]=body
    coordinator.api.request = modern
    coordinator.data = await coordinator._async_update_data()
    assert light.effect == "Follow Windows accent colour" and sent["rgb"]["effect"] == "accent"
    await light.async_turn_on(effect="Follow monitor colour")
    assert sent["rgb"]["effect"]=="monitor" and len(sent)==1
    await light.async_turn_on(rgb_color=(10,20,30))
    assert sent["rgb"]["effect"]=="solid"
    coordinator.exposure["follow_effects"]=False
    assert "Follow monitor colour" not in light.effect_list


async def migration():
    code = (Path(__file__).resolve().parents[1] / "custom_components/desklink/__init__.py").read_text()
    exec(code[code.index("async def async_migrate_entry"):code.index("async def async_setup_entry")], env)
    entry = SimpleNamespace(version=2, minor_version=1, unique_id="pc", entry_id="1")
    hass = SimpleNamespace(config_entries=Mock())
    registry.reset_mock()
    rows.extend([row("pc_session", "select"), row("other_session","select")])
    rows.append(row("pc_audio_output","select"))
    for version in (1,2):
        registry.reset_mock()
        hass.config_entries.reset_mock()
        entry.minor_version = version
        await env["async_migrate_entry"](hass,entry)
        hass.config_entries.async_update_entry.assert_called_once_with(entry,minor_version=3)
        entry.minor_version = 3
        await env["async_migrate_entry"](hass,entry)
        registry.async_remove.assert_called_once_with("select.pc_session")


asyncio.run(check())
asyncio.run(migration())
print("Single PC RGB entity, migration, Windows-only, vendor-only, all targets and partial failure passed")
