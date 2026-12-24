#!/usr/bin/env python3
"""A small client for Meety Nexus, to show how the Client API is used (doc/client-api.md).

  export NEXUS_URL=https://nexus.example.com
  example-client.py sign-in <code>       prints the token of this new device
  export NEXUS_TOKEN=<token>
  example-client.py listen               waits for a call, accepts it and prints the link
  example-client.py call <login name>    calls somebody and prints the link when they accept

Only the Python standard library. With --talk <seconds> behind the last two, the client does not print
the link but takes part in the conversation itself: it plays a tone, says whom it hears, and hangs up after
that time. It needs no sound card, only LiveKit's package: pip install livekit==1.3.0

One thing at a time, to stay short: a real client reads the stream while it sends requests.
"""

import array
import asyncio
import json
import math
import os
import random
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

try:
    from livekit import rtc
except ImportError:
    rtc = None  # Needed only with --talk.

API = os.environ.get("NEXUS_URL", "http://127.0.0.1:8090").rstrip("/") + "/api/v1/"
OVER = {"busy", "unavailable", "missed", "declined", "cancelled", "failed", "ended"}


class Refused(Exception):
    """The server understood the request and said no. `problem` says why."""

    def __init__(self, status, problem):
        super().__init__(f"{status} {problem.get('type', '')} {problem.get('title', '')}")
        self.status, self.problem = status, problem


def open_request(method, path, body=None, timeout=10):
    headers = {"Accept": "application/json, text/event-stream"}
    if token := os.environ.get("NEXUS_TOKEN"):
        headers["Authorization"] = f"Bearer {token}"
    if body is not None:
        headers["Content-Type"] = "application/json"
    data = None if body is None else json.dumps(body).encode()
    return urllib.request.urlopen(
        urllib.request.Request(API + path, data, headers, method=method), timeout=timeout
    )


def send(method, path, body=None):
    """Repeats a request whose result is not known. Every request of this API may be repeated."""
    for attempt in range(5):
        wait = 2**attempt
        try:
            with open_request(method, path, body) as answer:
                return json.loads(answer.read() or b"null")
        except urllib.error.HTTPError as error:
            try:
                problem = json.loads(error.read())
            except ValueError:
                problem = {}  # From a proxy, not from Nexus.
            if error.code not in (429, 502, 503, 504):
                raise Refused(error.code, problem) from None
            wait = int(error.headers.get("Retry-After") or wait)
        except OSError:
            pass  # No connection, or no answer in time.
        time.sleep(wait)
    sys.exit("The server cannot be reached.")


def situations():
    """Yields what is true now, each time that something has changed."""
    stream, known, wait = uuid.uuid4(), -1, 1
    while True:
        try:
            # The heartbeat comes every 5 seconds. 12 seconds of silence: the connection is broken.
            with open_request("GET", f"events?stream={stream}", timeout=12) as events:
                event = ""
                for line in events:
                    name, _, value = line.decode().rstrip("\n").partition(": ")
                    if name == "event":
                        event = value
                    if name != "data" or event == "heartbeat":
                        continue
                    if event == "sync":
                        known = -1  # Whatever we knew may be out of date.
                    elif event != "call" or json.loads(value)["revision"] <= known:
                        continue
                    wait, now = 1, send("GET", "calls/current")
                    if now["revision"] > known:
                        known = now["revision"]
                        yield now["current"]
        except urllib.error.HTTPError as error:
            if error.code == 401:
                sys.exit("This device is signed out.")
            wait = int(error.headers.get("Retry-After") or wait)
        except OSError:
            pass
        time.sleep(wait * random.uniform(0.5, 1))
        wait = min(wait * 2, 10)


def follow(call_id, talk):
    """Prints the states of a call. Once it is ready, takes part in it or prints the link."""
    shown = None
    for call in situations():
        if call is None or call["id"] != call_id:  # Over, so ask how it ended.
            call = send("GET", f"calls/{call_id}")["call"]
        if call["state"] != shown:
            shown = call["state"]
            print(shown, flush=True)
        if shown == "ready" and talk:
            return asyncio.run(take_part(call_id, talk))
        if shown == "ready":
            # Whoever has the link can enter the meeting. Open it; do not store it.
            print(send("POST", f"calls/{call_id}/join")["url"], flush=True)
            return
        if shown in OVER:
            return


def listen(talk):
    for call in situations():
        if call and call["role"] == "recipient" and call["state"] in ("connecting", "ringing"):
            print(f"{call['otherUser']['displayName']} calls ({call['type']})", flush=True)
            try:
                send("POST", f"calls/{call['id']}/ringing")  # The caller now hears that it rings.
                send("POST", f"calls/{call['id']}/accept")
            except Refused as refused:  # For example answered on another device.
                print(refused)
                continue
            return follow(call["id"], talk)


def call(login_name, talk):
    found = send("GET", "users?search=" + urllib.parse.quote(login_name))["users"]
    user = next((user for user in found if user["loginName"].lower() == login_name.lower()), None)
    if user is None:
        sys.exit("There is nobody with this login name.")
    # The same ID for every attempt: so one wish never becomes two calls.
    start = {"requestId": str(uuid.uuid4()), "userId": user["id"], "type": "audio"}
    follow(send("POST", "calls", start)["call"]["id"], talk)


# --- Taking part in the conversation (--talk) ---

RATE, FRAME = 48000, 480  # Samples in a second, and in 10 ms.


async def take_part(call_id, seconds):
    loop = asyncio.get_running_loop()
    call_over, time_over = loop.create_future(), loop.create_future()
    loop.call_later(seconds, time_over.set_result, None)

    def watch():  # Beside the conversation, because reading the stream waits.
        for current in situations():
            if current is None or current["id"] != call_id:
                return loop.call_soon_threadsafe(call_over.set_result, send("GET", f"calls/{call_id}")["call"])

    threading.Thread(target=watch, daemon=True).start()
    while True:
        # Right before entering, and only in memory. Asking again does no harm.
        given = await asyncio.to_thread(send, "POST", f"calls/{call_id}/media-credentials")
        room, lost = await enter(given["serverUrl"], given["accessToken"])
        print("inside", flush=True)
        await asyncio.wait({call_over, time_over, lost}, return_when=asyncio.FIRST_COMPLETED)
        if call_over.done() and not lost.done():
            print(f"{call_over.result()['state']}: {call_over.result()['endReason']}", flush=True)
            if call_over.result()["endReason"] == "timeLimit":  # The two may go on talking.
                await asyncio.wait({time_over, lost}, return_when=asyncio.FIRST_COMPLETED)
        if not lost.done():
            if not call_over.done():
                await asyncio.to_thread(send, "POST", f"calls/{call_id}/hang-up")
            await room.disconnect()
            return print("left", flush=True)
        if lost.result() == rtc.DisconnectReason.DUPLICATE_IDENTITY:
            # Never enter again by yourself here: the two would push each other out for ever.
            return print("connected elsewhere", flush=True)
        # After a short loss the SDK comes back by itself. This one is final, so look at the call: ending a call
        # ends its meeting, and that often arrives before the stream says so.
        over = call_over.result() if call_over.done() else (await asyncio.to_thread(send, "GET", f"calls/{call_id}"))["call"]
        if over["state"] != "ready":
            print(f"{over['state']}: {over['endReason']}", flush=True)
            return print("left", flush=True)
        print("connection lost", flush=True)
        await asyncio.sleep(1)


async def enter(server_url, access_token):
    """Returns the room, and what will hold the reason when the connection is lost for good."""
    room, lost = rtc.Room(), asyncio.get_running_loop().create_future()
    room.tasks = set()  # asyncio forgets tasks that nobody holds.

    def start(work):
        task = asyncio.create_task(work)
        room.tasks.add(task)

    room.on("disconnected", lambda reason: lost.done() or lost.set_result(reason))

    @room.on("track_subscribed")
    def _(track, publication, participant):
        if track.kind == rtc.TrackKind.KIND_AUDIO:
            start(hear(track, participant.name))

    await room.connect(server_url, access_token)
    source = rtc.AudioSource(RATE, 1)
    microphone = rtc.LocalAudioTrack.create_audio_track("tone", source)
    await room.local_participant.publish_track(
        microphone, rtc.TrackPublishOptions(source=rtc.TrackSource.SOURCE_MICROPHONE)
    )
    start(play(source))
    return room, lost


async def play(source):
    tone = array.array("h", (int(6000 * math.sin(2 * math.pi * 440 * n / RATE)) for n in range(RATE)))
    while True:
        for at in range(0, RATE, FRAME):
            await source.capture_frame(rtc.AudioFrame(tone[at : at + FRAME].tobytes(), RATE, 1, FRAME))


async def hear(track, name):
    """Says once that there is sound, not only a track."""
    async for event in rtc.AudioStream(track, sample_rate=RATE, num_channels=1):
        if max(map(abs, event.frame.data), default=0) > 500:
            return print(f"hears {name}", flush=True)


def main():
    arguments, talk = sys.argv[1:], None
    if arguments[-2:-1] == ["--talk"]:
        talk = float(arguments[-1])
        arguments = arguments[:-2]
        if rtc is None:
            sys.exit("--talk needs LiveKit's package: pip install livekit==1.3.0")
    try:
        match arguments:
            case ["sign-in", code]:
                print(send("POST", "devices", {"code": code, "deviceName": "Example"})["token"])
            case ["listen"]:
                listen(talk)
            case ["call", login_name]:
                call(login_name, talk)
            case _:
                sys.exit(__doc__)
    except Refused as refused:
        sys.exit(str(refused))


if __name__ == "__main__":
    main()
