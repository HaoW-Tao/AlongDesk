"""Python helpers for AlongDesk: CLI client, persistent worker.bridge, and zero-copy MMF reader."""

import ctypes
import json
import mmap
import struct
import subprocess
import uuid
from pathlib import Path


class AlongDeskError(RuntimeError):
    def __init__(self, error):
        super().__init__(f'{error["code"]}: {error["message"]}')
        self.details = error.get("details")


class _Recording:
    def recording_sources(self):
        return self.call("recording.sources")

    def recording_start(self, target="desktop", fps=60, max_height=0, capture_cursor=True,
                        output_directory=None, note=None):
        options = dict(target=target, fps=fps, maxHeight=max_height, captureCursor=capture_cursor)
        if output_directory is not None:
            options["outputDirectory"] = str(output_directory)
        if note is not None:
            options["note"] = note
        return self.call("recording.start", **options)

    def recording_status(self):
        return self.call("recording.status")

    def recording_stop(self):
        return self.call("recording.stop")


class AlongDeskClient(_Recording):
    def __init__(self, executable: str | Path, host_session: int):
        self.executable = str(Path(executable).resolve())
        self.host_session = host_session

    def start_host(self, route: str | None = None, **options):
        return self.call("host.start", **options, **({} if route is None else {"route": route}))

    def connect(self, route: str | None = None, **options):
        return self.call("session.connect", **options, **({} if route is None else {"route": route}))

    def set_relative_mouse(self, enabled: bool):
        return self.call("viewer.set", relativeMouse=enabled)

    def open_computer(self, open_request_id: str, route: str | None = None, **options):
        return self.call("computer.open", openRequestId=open_request_id, **options,
                         **({} if route is None else {"route": route}))

    def call(self, method: str, **parameters):
        result = subprocess.run(
            [self.executable, "--host-session", str(self.host_session), method, "--stdin"],
            input=json.dumps(parameters, ensure_ascii=False),
            capture_output=True,
            encoding="utf-8",
            creationflags=subprocess.CREATE_NO_WINDOW,
            timeout=190 if method.startswith("recording.") or method in ("session.disconnect", "session.logoff") else 65,
        )
        response = json.loads(result.stdout)
        if not response["ok"]:
            raise AlongDeskError(response["error"])
        return response["result"]


class AlongDeskWorkerBridge(_Recording):
    """Persistent stdio JSON-RPC bridge backed by `alongdeskctl worker.bridge`."""

    def __init__(
        self,
        executable: str | Path,
        host_session: int | None = None,
        allow_any_exe: bool = True,
        allowed_executables: list[str | Path] | None = None,
        default_transport: str = "sendInput",
        input_method: str | None = None,
        lock_input_method: bool = True,
    ):
        self.executable = str(Path(executable).resolve())
        self.host_session = host_session or int(ctypes.c_uint32().value or 0)
        if self.host_session == 0:
            sid = ctypes.c_uint32()
            ctypes.windll.kernel32.ProcessIdToSessionId(ctypes.windll.kernel32.GetCurrentProcessId(), ctypes.byref(sid))
            self.host_session = sid.value
        cmd = [self.executable, "--host-session", str(self.host_session), "worker.bridge"]
        if allow_any_exe:
            cmd.append("--allow-any-exe")
        for exe in allowed_executables or []:
            cmd.extend(["--allow-exe", str(Path(exe).resolve())])
        if default_transport != "sendInput":
            cmd.extend(["--default-transport", default_transport])
        if input_method:
            cmd.extend(["--input-method", input_method])
            if not lock_input_method:
                cmd.append("--no-lock-input-method")
        self._proc = subprocess.Popen(
            cmd,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            creationflags=subprocess.CREATE_NO_WINDOW,
            bufsize=1,
        )

    def call(self, method: str, **parameters):
        req_id = uuid.uuid4().hex
        assert self._proc.stdin and self._proc.stdout
        line = json.dumps({"id": req_id, "method": method, "params": parameters}, ensure_ascii=False)
        self._proc.stdin.write(line + "\n")
        self._proc.stdin.flush()
        raw = self._proc.stdout.readline()
        if not raw:
            err = self._proc.stderr.read() if self._proc.stderr else ""
            raise RuntimeError(f"worker.bridge EOF: {err}")
        response = json.loads(raw)
        if not response["ok"]:
            raise AlongDeskError(response["error"])
        return response["result"]

    def click(self, capture_id: str, x: int, y: int, button: str = "left", **options):
        return self.call("input.click", captureId=capture_id, x=x, y=y, button=button, **options)

    def scroll(self, capture_id: str, x: int, y: int, delta: int, horizontal: bool = False, **options):
        return self.call("input.scroll", captureId=capture_id, x=x, y=y, delta=delta,
                         horizontal=horizontal, **options)

    def close(self):
        if self._proc.poll() is None:
            try:
                assert self._proc.stdin
                self._proc.stdin.close()
                self._proc.wait(timeout=10)
            except Exception:
                self._proc.kill()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()


class AlongDeskFrameReader:
    """Zero-copy double-buffered reader for `Global\\AlongDesk-Frame-<SID>-<workerId>`."""

    HEADER = struct.Struct("<8sIIIIIIiiQqQ")

    def __init__(self, mapping_name: str, total_bytes: int):
        self.mapping_name = mapping_name
        self._mm = mmap.mmap(-1, total_bytes, tagname=mapping_name, access=mmap.ACCESS_READ)

    def read_latest(self):
        for _ in range(4):
            magic, version, flags, width, height, stride, active_slot, ox, oy, seq1, ticks, slot_bytes = (
                self.HEADER.unpack_from(self._mm, 0)
            )
            if magic != b"ADFRM001" or version != 1:
                raise RuntimeError("Invalid AlongDesk frame header.")
            offset = 64 + active_slot * slot_bytes
            data = self._mm[offset : offset + stride * height]
            seq2 = struct.unpack_from("<Q", self._mm, 40)[0]
            if seq1 == seq2:
                return {
                    "sequence": seq1,
                    "running": bool(flags & 1),
                    "clientOnly": bool(flags & 2),
                    "width": width,
                    "height": height,
                    "stride": stride,
                    "origin": (ox, oy),
                    "ticks": ticks,
                    "bgra": data,
                }
        raise RuntimeError("Frame writer contended during read.")

    def close(self):
        self._mm.close()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()
