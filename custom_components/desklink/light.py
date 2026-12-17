from homeassistant.components.light import LightEntity, ColorMode, LightEntityFeature
from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    coordinator = entry.runtime_data
    async_add_entities([Lighting(coordinator, "light", "Dynamic Lighting")])
    remaining = {"icue": "Corsair iCUE", "chroma": "Razer Chroma"}

    def discover():
        for key in list(remaining):
            if coordinator.data.get(key) is not None:
                async_add_entities([VendorLighting(coordinator, key, remaining.pop(key))])

    discover()
    entry.async_on_unload(coordinator.async_add_listener(discover))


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
        await self.send(self.key, body)

    async def async_turn_off(self, **kwargs):
        await self.send(self.key, {"state": "OFF"})


class VendorLighting(Lighting):
    _attr_supported_features = LightEntityFeature.EFFECT
    _attr_effect_list = ["Solid", "Vendor profile"]

    @property
    def effect(self):
        return "Solid" if (self.value or {}).get("controlled") else "Vendor profile"

    async def async_turn_on(self, **kwargs):
        if kwargs.get("effect") == "Vendor profile":
            await self.send(self.key, {"release": True})
            return
        await super().async_turn_on(**kwargs)
