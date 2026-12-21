"""Numeric controls advertised by DeskLink."""

from homeassistant.components.number import NumberEntity, NumberMode
from homeassistant.exceptions import HomeAssistantError

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    coordinator = entry.runtime_data
    coordinator.platform(
        entry, async_add_entities, "number",
        (_fade_control, "fade_time", "RGB effect fade time"),
        group="numbers", discover=DeskNumber,
    )


def _fade_control(coordinator, key, name):
    factory = DeskNumber if key in coordinator.catalog.get("number", {}) else FadeTime
    return factory(coordinator, key, name)


class DeskNumber(DeskEntity, NumberEntity):
    _attr_mode = NumberMode.SLIDER

    def __init__(self, coordinator, key, name):
        super().__init__(coordinator, key, name)
        self.definition = coordinator.catalog["number"][key]

    @property
    def icon(self):
        return "mdi:" + self.definition.get("icon", "tune")

    @property
    def native_unit_of_measurement(self):
        return self.definition.get("unit")

    @property
    def native_min_value(self):
        return self.definition["min"]

    @property
    def native_max_value(self):
        return self.definition["max"]

    @property
    def native_step(self):
        return self.definition["step"]

    def _valid(self, value):
        if not self.definition or type(value) not in (int, float):
            return False
        if not self.native_min_value <= value <= self.native_max_value:
            return False
        steps = (value - self.native_min_value) / self.native_step
        return abs(steps - round(steps)) <= 1e-6

    @property
    def value(self):
        return self.native_value

    @property
    def native_value(self):
        value = self.coordinator.data.get("numbers", {}).get(self.key)
        return value if self._valid(value) else None

    async def async_set_native_value(self, value: float) -> None:
        if not self._valid(value):
            raise HomeAssistantError("Value outside the supported range or step")
        await self.send(f"numbers/{self.key}", {"value": value})


class FadeTime(DeskEntity, NumberEntity):
    """Keep the 2.24.0 wire format for older PCs."""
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
