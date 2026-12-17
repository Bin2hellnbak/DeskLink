"""Expose the PC's local power-on request in the device automation picker."""
from homeassistant.components.device_automation import DEVICE_TRIGGER_BASE_SCHEMA
from homeassistant.components.homeassistant.triggers import event

from . import TURN_ON_EVENT

TRIGGER_SCHEMA = DEVICE_TRIGGER_BASE_SCHEMA.extend({"type": "turn_on_requested"})


async def async_get_triggers(hass, device_id):
    return [{
        "platform": "device",
        "domain": "desklink",
        "device_id": device_id,
        "type": "turn_on_requested",
    }]


async def async_attach_trigger(hass, config, action, trigger_info):
    event_config = event.TRIGGER_SCHEMA({
        "platform": "event",
        "event_type": TURN_ON_EVENT,
        "event_data": {"device_id": config["device_id"]},
    })
    return await event.async_attach_trigger(
        hass, event_config, action, trigger_info, platform_type="device"
    )
