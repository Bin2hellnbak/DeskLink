"""PC power and locally defined command buttons."""
from homeassistant.components.button import ButtonEntity
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers import entity_registry as er

from . import DeskEntity


async def async_setup_entry(hass, entry, async_add_entities):
    entry.runtime_data.platform(entry, async_add_entities, "button",
                                (PowerButton, "shutdown", "Shutdown"),
                                (PowerButton, "restart", "Restart"),
                                (PowerButton, "sleep", "Sleep"),
                                (PowerButton, "lock", "Lock"), discover=DiscoveredButton)

    coordinator = entry.runtime_data
    known = {}
    prefix = f"{coordinator.uid}_custom_"
    initialized = False

    def sync():
        nonlocal initialized
        current = coordinator.exposure.get("custom")
        if not isinstance(current, dict) or (initialized and known == current):
            return
        registry = er.async_get(hass)
        if not initialized and coordinator.online:
            # Include buttons removed on the PC while HA was stopped.
            for record in er.async_entries_for_config_entry(registry, entry.entry_id):
                if (record.platform == "desklink" and record.entity_id.startswith("button.")
                        and record.unique_id.startswith(prefix)
                        and record.unique_id[len(prefix):] not in current):
                    registry.async_remove(record.entity_id)
            initialized = True

        for key, old_name in known.items():
            if current.get(key) == old_name:
                continue
            entity_id = registry.async_get_entity_id("button", "desklink", prefix + key)
            record = registry.async_get(entity_id) if entity_id else None
            if record and record.config_entry_id == entry.entry_id:
                if key in current:
                    registry.async_update_entity(entity_id, original_name=current[key])
                else:
                    registry.async_remove(entity_id)

        additions = [CustomButton(coordinator, "custom_" + key, name)
                     for key, name in current.items() if key not in known]
        known.clear()
        known.update(current)
        if additions:
            async_add_entities(additions)

    entry.async_on_unload(coordinator.async_add_listener(sync))
    sync()


class PowerButton(DeskEntity, ButtonEntity):
    _icons = {"shutdown": "mdi:power", "restart": "mdi:restart", "sleep": "mdi:power-sleep", "lock": "mdi:lock"}

    @property
    def icon(self):
        return self._icons[self.key]

    @property
    def value(self):
        if self.coordinator.online and self.coordinator.exposure.get(self.key):
            return True
        return None

    async def async_press(self):
        if not self.available or not self.value:
            raise HomeAssistantError("PC is offline or the command is disabled")
        await self.coordinator.api.request(f"commands/{self.key}", {"confirm": True})


class DiscoveredButton(DeskEntity, ButtonEntity):
    @property
    def icon(self):
        return "mdi:" + self.coordinator.catalog.get("button", {}).get(self.key, {}).get("icon", "gesture-tap")

    @property
    def value(self):
        c = self.coordinator
        if (c.online and self.key in c.catalog.get("button", {})
                and c.exposure.get("actions", {}).get(self.key) is True):
            return True
        return None

    async def async_press(self):
        if not self.available or not self.value:
            raise HomeAssistantError("PC is offline or the command is disabled")
        await self.coordinator.api.request(f"actions/{self.key}", {"confirm": True})


class CustomButton(DeskEntity, ButtonEntity):
    _attr_icon = "mdi:console"

    @property
    def name(self):
        return self.coordinator.exposure.get("custom", {}).get(self.key[7:], self._attr_name)

    @property
    def value(self):
        if self.coordinator.online and self.key[7:] in self.coordinator.exposure.get("custom", {}):
            return True
        return None

    async def async_press(self):
        if not self.available or not self.value:
            raise HomeAssistantError("PC is offline or the command is disabled")
        await self.coordinator.api.request(f"commands/custom/{self.key[7:]}", {"confirm": True})
