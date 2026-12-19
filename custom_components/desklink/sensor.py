from homeassistant.components.sensor import SensorEntity, SensorDeviceClass, SensorStateClass
from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(entry, async_add_entities, "sensor", (Metric, "cpu", "CPU usage"),
                                (Metric, "memory", "Memory usage"), (Metric, "uptime", "Uptime"))


class Metric(DeskEntity, SensorEntity):
    _attr_state_class = SensorStateClass.MEASUREMENT

    def __init__(self, coordinator, key, name):
        super().__init__(coordinator, key, name)
        self._attr_native_unit_of_measurement = "s" if key == "uptime" else "%"
        if key == "uptime":
            self._attr_device_class = SensorDeviceClass.DURATION
            self._attr_suggested_unit_of_measurement = "h"

    @property
    def native_value(self):
        return self.value
