from homeassistant.components.sensor import SensorEntity, SensorDeviceClass, SensorStateClass
from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    async_add_entities([Metric(entry.runtime_data, key, name) for key, name in
                        (("cpu", "CPU usage"), ("memory", "Memory usage"), ("uptime", "Uptime"))])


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
