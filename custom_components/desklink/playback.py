"""A transient DeskLink queue. Only the current file is transferred to Windows."""
import asyncio
import time
from uuid import uuid4

from homeassistant.exceptions import HomeAssistantError

from .audio import fetch_audio


class Queue:
    def __init__(self, owner):
        self.players = [owner]
        self.lock = asyncio.Lock()
        self.pending = []
        self.history = []
        self.item = None
        self.token = None
        self.advancing = False

    def notify(self):
        for player in self.players:
            player.async_write_ha_state()

    def clear(self):
        self.pending.clear()
        self.history.clear()
        self.notify()

    async def refresh(self):
        await asyncio.gather(*(p.coordinator.async_refresh() for p in self.players))

    async def broadcast(self, path, body):
        results = await asyncio.gather(
            *(p.coordinator.api.request(path, body) for p in self.players),
            return_exceptions=True,
        )
        for result in results:
            if isinstance(result, BaseException):
                raise result

    async def transport(self, action, token, **params):
        targets = list(self.players)

        async def offset(player):
            before = time.monotonic()
            clock = await player.coordinator.api.request("media/clock")
            return clock["ms"] - 500 * (before + time.monotonic())

        offsets = []
        if len(targets) > 1 and action in ("start", "play", "seek"):
            offsets = await asyncio.gather(*(offset(p) for p in targets))
        # Translate a common deadline into each PC's clock using its RTT midpoint.
        deadline = time.monotonic() * 1000 + 350

        async def command(index, player):
            data = {"id": token, "action": action, **params}
            if offsets:
                data["at"] = round(deadline + offsets[index])
            await player.coordinator.api.request("media/transport", data)

        results = await asyncio.gather(
            *(command(i, p) for i, p in enumerate(targets)), return_exceptions=True
        )
        for result in results:
            if isinstance(result, BaseException):
                raise result

    async def start(self, item, **params):
        owner = self.players[0]
        data = await fetch_audio(owner.hass, owner.entity_id, item)
        token = uuid4().hex
        try:
            await self.broadcast(f"media/prepare?id={token}", data)
            await self.transport("start", token, **params)
        except BaseException:
            # A failed upload must not start playback later or stop unrelated media.
            for action in ("cancel", "stop"):
                await asyncio.gather(*(p.coordinator.api.request(
                    "media/transport", {"id": token, "action": action}
                ) for p in self.players), return_exceptions=True)
            raise
        self.item = item
        self.token = token
        await self.refresh()

    async def submit(self, item, mode, announce=False):
        async with self.lock:
            if announce:
                owner = self.players[0]
                data = await fetch_audio(owner.hass, owner.entity_id, item)
                await self.broadcast("media/announce", data)
                return
            if mode not in ("replace", "add", "next", "play"):
                raise HomeAssistantError("Unknown queue action")
            if self.token and mode in ("add", "next"):
                if len(self.pending) >= 100:
                    raise HomeAssistantError("DeskLink queue is full")
                if mode == "next":
                    self.pending.insert(0, item)
                else:
                    self.pending.append(item)
            else:
                old = self.item
                await self.start(item)
                if mode == "replace":
                    self.history.clear()
                    self.pending.clear()
                elif old:
                    self.history = (self.history + [old])[-100:]
            self.notify()

    async def advance(self, expected=None, previous=False):
        async with self.lock:
            if not self.token or (expected and self.token != expected):
                return
            old = self.item
            if previous:
                if self.history:
                    await self.start(self.history[-1])
                    self.history.pop()
                    self.pending.insert(0, old)
                    del self.pending[100:]
                else:
                    await self.transport("seek", self.token, position=0)
                    await self.refresh()
            elif self.pending:
                await self.start(self.pending[0])
                self.pending.pop(0)
                self.history = (self.history + [old])[-100:]
            else:
                if not expected:
                    await self.transport("stop", self.token)
                self.token = self.item = None
                self.history.clear()
                await self.refresh()
            self.notify()

    async def control(self, action, **params):
        async with self.lock:
            if self.token:
                await self.transport(action, self.token, **params)
                if action == "stop":
                    self.token = self.item = None
                    self.clear()
                await self.refresh()

    def observe(self, player):
        if not self.players or player is not self.players[0] or self.advancing or not self.token:
            return
        if player.playback.get("ended") != self.token:
            if not self.lock.locked() and player.playback and player.playback.get("trackId") != self.token:
                self.token = self.item = None
                self.clear()
            return
        self.advancing = True
        player.hass.async_create_task(self._ended(self.token))

    async def _ended(self, token):
        try:
            await self.advance(token)
        except HomeAssistantError:
            if self.token == token:
                self.token = self.item = None
                self.clear()
            raise
        finally:
            self.advancing = False
            if self.players:
                self.observe(self.players[0])

    async def join(self, new):
        async with self.lock:
            if len(self.players) + len(new) > 16:
                raise HomeAssistantError("A DeskLink group supports up to 16 PCs")
            if any(len(p.queue.players) != 1 or p.queue.token for p in new):
                raise HomeAssistantError("Ungroup or stop the other DeskLink player first")
            original = self.players.copy()
            self.players.extend(new)
            try:
                if self.token:
                    state = original[0].value or {}
                    await self.start(self.item, position=state.get("position", 0),
                                     paused=state.get("state") == "paused")
            except BaseException:
                self.players = original
                raise
            for player in new:
                player.queue = self
            self.notify()

    async def leave(self, player, removing=False):
        async with self.lock:
            if player not in self.players or len(self.players) == 1:
                return
            if self.token and player.available:
                try:
                    await player.coordinator.api.request(
                        "media/transport", {"action": "stop", "id": self.token}
                    )
                except HomeAssistantError:
                    pass
            self.players.remove(player)
            player.queue = Queue(player)
            if not removing:
                player.async_write_ha_state()
            self.notify()
