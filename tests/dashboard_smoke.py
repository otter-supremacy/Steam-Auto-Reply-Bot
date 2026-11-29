"""Exercise a local dashboard from its release archive without Steam or Groq credentials."""

import argparse
import hashlib
from http.cookiejar import CookieJar
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import HTTPCookieProcessor, ProxyHandler, Request, build_opener
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def check(worker, data, port):
    args = [str(worker), "--data-dir", str(data), "--port", str(port)]
    process = subprocess.Popen([args[0], "serve", *args[1:]], stdout=subprocess.DEVNULL)
    origin = f"http://127.0.0.1:{port}"
    opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(CookieJar()))
    paired = False

    def request(path, *, method="GET", body=None, allowed=True, site=None, expected=200):
        headers = {"X-Steam-Reply-Request": "1"} if allowed else {}
        if site:
            headers["Origin"] = site
        if body is not None:
            headers["Content-Type"] = "application/json"
            body = json.dumps(body).encode()
        try:
            response = opener.open(Request(origin + path, method=method, headers=headers, data=body), timeout=5)
        except HTTPError as error:
            response = error
        with response:
            assert response.code == expected, f"{method} {path}: {response.code}, expected {expected}"
            data = response.read()
            if data and response.headers.get_content_type() == "application/json":
                return json.loads(data)
            return data

    try:
        deadline = time.monotonic() + 30
        while True:
            try:
                html = request("/")
                break
            except URLError:
                if process.poll() is not None or time.monotonic() > deadline:
                    raise
                time.sleep(0.15)

        assert b"Steam auto reply bot" in html and b"Set up Groq" in html
        assert b"Created by Otter" in html and b"owner-tab" in html and b"Leave selected" in html
        assert request("/assets/otter.webp").startswith(b"RIFF")
        assert request("/assets/river-at-dusk.webp").startswith(b"RIFF")
        request("/api/state", expected=401)
        request("/api/session", method="POST", body={"key": "invalid"}, expected=401)
        key = subprocess.check_output([args[0], "dashboard-key", *args[1:]], text=True).strip()
        request("/api/session", method="POST", body={"key": key}, expected=204)
        paired = True
        request("/api/state", site="https://other.example", expected=403)
        request("/api/accounts", method="POST", body={"label": "Rejected"}, allowed=False, expected=403)

        state = request("/api/state")
        if state["accounts"]:
            [profile] = state["accounts"]
            assert profile["label"] == "Smoke test" and profile["paused"]
            settings = request(f"/api/accounts/{profile['id']}/settings")
            assert settings["afk"]["message"] == "Away for a bit."
            assert settings["groupReplies"]["excludedGroupIds"] == ["42"]
            assert settings["groupReplies"]["autoLeaveReadOnlyGroups"] and settings["autoJoinGroups"]["enabled"]
            status = request("/api/groq")
            assert status["qwenMode"] == "separate" and status["qwenConfigured"]
            return

        profile = request("/api/accounts", method="POST", body={"label": "Smoke test"})
        assert len(profile["id"]) == 32 and not profile["paused"]
        endpoint = f"/api/accounts/{profile['id']}"
        settings = request(endpoint + "/settings")
        assert not settings["afk"]["enabled"] and not settings["groupReplies"]["enabled"]
        assert not settings["groupReplies"]["autoLeaveReadOnlyGroups"] and not settings["autoJoinGroups"]["enabled"]
        request(endpoint + "/groups", expected=400)
        request(endpoint + "/groups", method="POST", body={"requestId": "c70407c2-0ee2-4fbe-b501-a7f204a7d53c", "groups": []}, expected=400)
        request(endpoint + "/group-regulars", expected=400)
        settings["afk"]["enabled"] = True
        settings["afk"]["message"] = "Away for a bit."
        settings["groupReplies"]["excludedGroupIds"] = ["42"]
        settings["groupReplies"]["autoLeaveReadOnlyGroups"] = True
        settings["autoJoinGroups"]["enabled"] = True
        assert request(endpoint + "/settings", method="PUT", body=settings) == settings
        assert request(endpoint + "/pause", method="POST")["paused"]
        assert request("/api/state")["accounts"][0]["paused"]
        assert request("/api/groq/preview", method="POST", body={
            "accountId": profile["id"], "message": "hello", "startWith": "gpt"
        })["reply"] is None
        request("/api/groq/key", method="PUT", body={"key": "invalid"}, expected=400)
        sample = "gsk_smoke_fixture_never_sent_out"
        saved = request("/api/groq/key", method="PUT", body={"key": sample})
        assert saved["gptConfigured"] and sample not in json.dumps(saved)
        shared = request("/api/groq/qwen", method="PUT", body={"mode": "shared"})
        assert shared["qwenConfigured"] and shared["qwenMode"] == "shared"
        removed = request("/api/groq/key", method="DELETE")
        assert not removed["gptConfigured"] and not removed["qwenConfigured"]
        separate = request("/api/groq/qwen", method="PUT", body={"mode": "separate", "key": sample})
        assert separate["qwenConfigured"] and sample not in json.dumps(separate)
        assert sample not in (data / "settings.json").read_text(encoding="utf-8")
        if os.name != "nt":
            assert (data / "groq-qwen.secret").stat().st_mode & 0o777 == 0o600
    finally:
        if process.poll() is None:
            try:
                if paired:
                    request("/api/shutdown", method="POST", expected=204)
                    process.wait(timeout=10)
            finally:
                if process.poll() is None:
                    process.terminate()
                    process.wait(timeout=10)
        if paired:
            assert process.returncode == 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", choices=("win-x64", "linux-x64", "linux-arm64"), required=True)
    args = parser.parse_args()
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    archive = ROOT / "artifacts" / "releases" / f"Steam-Auto-Reply-Bot-{version}-{args.runtime}.zip"
    with archive.open("rb") as file:
        assert hashlib.file_digest(file, "sha256").hexdigest() == archive.with_name(archive.name + ".sha256").read_text().split()[0]
    with tempfile.TemporaryDirectory(prefix="steam-reply-smoke-") as temporary:
        root = Path(temporary)
        with zipfile.ZipFile(archive) as release:
            release.extractall(root)
            if args.runtime != "win-x64":
                executable = release.getinfo("SteamAutoReplyBot")
                assert executable.external_attr >> 16 & 0o111
                (root / "SteamAutoReplyBot").chmod(0o755)
        worker = root / ("worker/SteamAutoReplyBot.exe" if args.runtime == "win-x64" else "SteamAutoReplyBot")
        with socket.socket() as server:
            server.bind(("127.0.0.1", 0))
            port = server.getsockname()[1]
        data = root / "test-data"
        check(worker, data, port)
        check(worker, data, port)
    print(f"{args.runtime} dashboard authorization, key handling, settings, and restart checks passed.")


if __name__ == "__main__":
    main()
