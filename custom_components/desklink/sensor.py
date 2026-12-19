from homeassistant.components.sensor import SensorEntity, SensorDeviceClass, SensorStateClass
from . import DeskEntity


# Additional sensors are opt-in, including on upgrades from older PC versions.
EXTRA = {
    "accent_color": ("Windows accent colour", "palette", None, None),
    "windows_theme": ("Windows theme", "theme-light-dark", None, None),
    "app_theme": ("App theme", "application", None, None),
    "session_state": ("Session state", "lock", None, None),
    "idle_time": ("Idle time", "timer-outline", "s", SensorDeviceClass.DURATION),
    "memory_used": ("Memory used", "memory", "GiB", SensorDeviceClass.DATA_SIZE),
    "memory_available": ("Memory available", "memory", "GiB", SensorDeviceClass.DATA_SIZE),
    "disk_usage": ("System drive usage", "harddisk", "%", None),
    "disk_free": ("System drive free space", "harddisk", "GiB", SensorDeviceClass.DATA_SIZE),
    "download_rate": ("Download speed", "download-network", "Mbit/s", SensorDeviceClass.DATA_RATE),
    "upload_rate": ("Upload speed", "upload-network", "Mbit/s", SensorDeviceClass.DATA_RATE),
    "display_count": ("Display count", "monitor-multiple", None, None),
    "display_resolution": ("Primary resolution", "monitor", None, None),
    "refresh_rate": ("Primary refresh rate", "monitor", "Hz", SensorDeviceClass.FREQUENCY),
    "power_source": ("Power source", "power-plug", None, None),
    "battery_level": ("Battery level", "battery", "%", SensorDeviceClass.BATTERY),
    "battery_status": ("Battery status", "battery-charging", None, None),
}


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(entry, async_add_entities, "sensor", (Metric, "cpu", "CPU usage"),
                                (Metric, "memory", "Memory usage"), (Metric, "uptime", "Uptime"))
    entry.runtime_data.platform(entry, async_add_entities, "sensor",
                                *((PcMetric, key, spec[0]) for key, spec in EXTRA.items()),
                                group="sensors", discover=PcMetric)


class PcMetric(DeskEntity, SensorEntity):
    def __init__(self, coordinator, key, name):
        super().__init__(coordinator, key, name)
        descriptor = coordinator.catalog.get("sensor", {}).get(key)
        if descriptor:
            icon = descriptor.get("icon", "gauge")
            unit = descriptor.get("unit")
            kind = descriptor.get("deviceClass", "").upper()
            device_class = getattr(SensorDeviceClass, kind, None) if kind and not kind.startswith("_") else None
        else:
            _, icon, unit, device_class = EXTRA[key]
        self._attr_icon = f"mdi:{icon}"
        self._attr_device_class = device_class
        self._attr_native_unit_of_measurement = unit
        if (descriptor.get("measurement") if descriptor else unit or key == "display_count"):
            self._attr_state_class = SensorStateClass.MEASUREMENT

    @property
    def value(self):
        return self.coordinator.data.get("sensors", {}).get(self.key)

    @property
    def native_value(self):
        return self.value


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
