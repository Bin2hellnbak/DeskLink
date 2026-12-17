from homeassistant.components.light import LightEntity, ColorMode
from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    async_add_entities([Lighting(entry.runtime_data, "light", "Dynamic Lighting")])


class Lighting(DeskEntity, LightEntity):
    _attr_supported_color_modes = {ColorMode.RGB}
    _attr_color_mode = ColorMode.RGB

    @property
    def is_on(self):
        return (self.value or {}).get("enabled")

    @property
    def brightness(self):
        return round((self.value or {}).get("level", 0) * 255 / 100)

    @property
    def rgb_color(self):
        return tuple(self.value[k] for k in "rgb") if self.value else None

    async def async_turn_on(self, **kwargs):
        body = {"state": "ON"}
        if "brightness" in kwargs:
            body["brightness"] = round(kwargs["brightness"] * 100 / 255)
        if "rgb_color" in kwargs:
            body["color"] = dict(zip("rgb", kwargs["rgb_color"]))
        await self.send("light", body)

    async def async_turn_off(self, **kwargs):
        await self.send("light", {"state": "OFF"})
