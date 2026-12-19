"""One PC RGB entity per paired DeskLink PC."""

from homeassistant.components.light import LightEntity, ColorMode, LightEntityFeature
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers import entity_registry as er

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    coordinator = entry.runtime_data
    # Retain the original Dynamic Lighting unique ID and any user customizations.
    registry = er.async_get(hass)
    obsolete = {f"{coordinator.uid}_icue", f"{coordinator.uid}_chroma"}
    for item in er.async_entries_for_config_entry(registry, entry.entry_id):
        if (item.platform == "desklink" and item.entity_id.startswith("light.")
                and item.unique_id in obsolete):
            registry.async_remove(item.entity_id)
    coordinator.platform(entry, async_add_entities, "light", (Lighting, "light", "PC RGB"))


class Lighting(DeskEntity, LightEntity):
    _attr_supported_color_modes = {ColorMode.RGB}
    _attr_color_mode = ColorMode.RGB
    _effects = {"Solid":"solid", "Rainbow cycle":"cycle", "Rainbow wave":"wave"}
    _names = {"icue": "Corsair iCUE", "chroma": "Razer Chroma", "aura": "ASUS Aura", "light": "Dynamic Lighting"}

    @property
    def targets(self):
        return {key: self.coordinator.data[key] for key in self._names
                if self.coordinator.data.get(key) is not None}

    @property
    def value(self):
        # Prefer an active SDK colour, then Windows. Keep a colour while off.
        values = list(self.targets.values())
        for field in ("enabled", "controlled"):
            for item in values:
                if item.get(field):
                    return item
        return self.coordinator.data.get("light") or (values[0] if values else None)

    @property
    def is_on(self):
        return (self.value or {}).get("enabled")

    @property
    def brightness(self):
        return round((self.value or {}).get("level", 0) * 255 / 100)

    @property
    def rgb_color(self):
        value = self.value
        return tuple(value[k] for k in "rgb") if value else None

    @property
    def supported_features(self):
        return LightEntityFeature.EFFECT if self.effect_list else 0

    @property
    def effect_list(self):
        vendors = [item for key, item in self.targets.items() if key != "light"]
        if not vendors:
            return None
        if all("effect" in item for item in vendors):
            return [*self._effects, "Vendor profile"]
        return ["Solid", "Vendor profile"]

    @property
    def effect(self):
        if not self.effect_list:
            return None
        for item in self.targets.values():
            if item.get("controlled"):
                return next((name for name, code in self._effects.items() if code == item.get("effect")), "Solid")
        return "Vendor profile"

    async def _apply(self, targets, body):
        if not targets:
            raise HomeAssistantError("No compatible lighting controls available")
        fallback = {"brightness": self.value["level"] or 100, "color": dict(zip("rgb", self.rgb_color))}
        if self.effect in self._effects and "effect" in (self.value or {}):
            fallback["effect"] = self._effects[self.effect]
        errors = await self.coordinator.set_rgb(targets, body, fallback)
        failures = [f"{self._names[key]} ({result})"
                    for key, result in errors.items()]
        if failures:
            raise HomeAssistantError("Could not update " + ", ".join(failures))

    async def async_turn_on(self, **kwargs):
        targets = self.targets
        if kwargs.get("effect") == "Vendor profile":
            await self._apply([key for key in targets if key != "light"], {"release": True})
            return
        body = {"state": "ON"}
        if self.effect_list and "Rainbow cycle" in self.effect_list:
            effect = kwargs.get("effect") or ("Solid" if "rgb_color" in kwargs else self.effect)
            body["effect"] = self._effects.get(effect, "solid")
            if body["effect"] != "solid":
                targets = {key: item for key, item in targets.items() if key != "light"}
        if "brightness" in kwargs:
            body["brightness"] = max(1, round(kwargs["brightness"] * 100 / 255))
        if "rgb_color" in kwargs:
            body["color"] = dict(zip("rgb", kwargs["rgb_color"]))
        if len(targets) > 1:
            # Align previously independent lights even on a brightness-only change.
            body.setdefault("brightness", self.value["level"] or 100)
            body.setdefault("color", dict(zip("rgb", self.rgb_color)))
        await self._apply(targets, body)

    async def async_turn_off(self, **kwargs):
        await self._apply(self.targets, {"state": "OFF"})
