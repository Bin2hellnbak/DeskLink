import ipaddress
import re

import voluptuous as vol
from homeassistant import config_entries
from homeassistant.helpers import selector

from . import Api, AccessDenied, Offline


class DeskLinkFlow(config_entries.ConfigFlow, domain="desklink"):
    VERSION = 2
    MINOR_VERSION = 3

    async def async_step_zeroconf(self, discovery_info):
        props = discovery_info.properties
        uid = props.get("id", "")
        if not re.fullmatch("[A-F0-9]{24}", uid) or discovery_info.port != 48526:
            return self.async_abort(reason="invalid")
        hosts = [str(ip) for ip in discovery_info.ip_addresses
                 if isinstance(ip, ipaddress.IPv4Address) and not
                 (ip.is_loopback or ip.is_unspecified or ip.is_multicast or ip.is_reserved)]
        if not hosts:
            return self.async_abort(reason="invalid")
        await self.async_set_unique_id(uid)
        self.hosts = hosts[:4]
        self.uid = uid
        for entry in self._async_current_entries():
            if entry.unique_id == uid:
                if entry.data["host"] not in self.hosts:
                    try:
                        data, _ = await self._connect(entry.data["key"])
                    except Offline:
                        pass
                    else:
                        self.hass.config_entries.async_update_entry(entry, data=data)
                return self.async_abort(reason="already_configured")
        self.context["title_placeholders"] = {"name": "PC " + uid[:12]}
        return await self.async_step_pair()

    async def _connect(self, key):
        for host in self.hosts:
            data = {"host": host, "key": key}
            try:
                return data, await Api(self.hass, data).request("state")
            except AccessDenied:
                raise
            except Offline:
                continue
        raise Offline("No matching certificate on this network")

    async def async_step_pair(self, user_input=None):
        errors = {}
        if user_input:
            key = user_input["key"].strip()
            if not re.fullmatch(r"[A-F0-9]{64}\.[A-F0-9]{48}", key) or not key.startswith(self.uid):
                errors["base"] = "invalid_auth"
            else:

                try:
                    data, state = await self._connect(key)
                except AccessDenied:
                    errors["base"] = "invalid_auth"
                except Offline:
                    errors["base"] = "cannot_connect"
                else:
                    return self.async_create_entry(title=state["name"], data=data)
        return self.async_show_form(
            step_id="pair", errors=errors, description_placeholders=self.context["title_placeholders"],
            data_schema=vol.Schema({vol.Required("key"): selector.TextSelector(
                selector.TextSelectorConfig(type=selector.TextSelectorType.PASSWORD))}))
