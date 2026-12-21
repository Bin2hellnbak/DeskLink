"""Persistent SimpleSyncRGB fade time, exposed in seconds."""

from homeassistant.components.number import NumberEntity, NumberMode
from homeassistant.exceptions import HomeAssistantError

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(
        entry, async_add_entities, "number", (FadeTime, "fade_time", "Fade time"),
        group="numbers",
    )


class FadeTime(DeskEntity, NumberEntity):
    _attr_icon = "mdi:timer-outline"
    _attr_native_unit_of_measurement = "s"
    _attr_native_min_value = 0.0
    _attr_native_max_value = 5.0
    _attr_native_step = 0.05
    _attr_mode = NumberMode.SLIDER

    @property
    def native_value(self):
        ms = self.coordinator.data.get(self.key)
        if type(ms) is int and 0 <= ms <= 5000 and ms % 50 == 0:
            return ms / 1000
        return None

    async def async_set_native_value(self, value: float) -> None:
        if not 0 <= value <= 5 or abs(value * 20 - round(value * 20)) > 1e-6:
            raise HomeAssistantError("Choose 0 to 5 seconds in steps of 0.05 seconds")
        await self.send("fade", {"milliseconds": round(value * 20) * 50})
