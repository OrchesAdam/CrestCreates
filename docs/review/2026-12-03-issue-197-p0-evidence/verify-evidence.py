"""Archive-scope verification for the Issue #197 P0 evidence package.

The original working copy (SDK, package cache, generated packages, source
copies, native ELF binaries, ~4.8G) lives in a temporary /tmp workspace; see
README.md. This archived copy keeps the logs, the three candidate .nupkg
files, the consumer lock file / restore assets and the recorded checksums,
and verifies everything that can be re-checked without a database:

  - per-case exit codes (logs/status.tsv) and sentinel markers
  - inherited PalORM suite counts (824 / 278 / 727, zero skipped)
  - candidate package identity: SHA256 vs logs/candidate-package-sha256.txt
    and SHA512 contentHash vs candidate-consumer/packages.lock.json
  - native ELF binaries only if they are present next to this directory;
    otherwise only the recorded SHA256 entries (logs/native-sha256.txt)
    are asserted, because the binaries themselves are not committed.

Run from this directory: python verify-evidence.py
Expected final line: P0_LOCAL_EVIDENCE_OK
"""

import base64
import hashlib
import json
import sys
from pathlib import Path

root = Path(__file__).resolve().parent
logs = root / "logs"

status = {
    name: int(code)
    for name, code in map(str.split, (logs / "status.tsv").read_text().splitlines())
}
expected = {
    "driver-net10": 0,
    "inherited-build": 0,
    "inherited-core": 0,
    "inherited-sourcegen": 0,
    "inherited-integration": 0,
    "consumer-net10-runtime-red": 1,
    "analyzer-net10": 1,
    "retarget-net10": 1,
    "consumer-jit": 0,
    "consumer-native": 0,
    "probe-same-session-rollback": 0,
    "probe-expired-transaction": 0,
    "probe-external-connection": 10,
    "consumer-native-external-red": 10,
    "fork-package-distinct-ids-native": 0,
    "crest-net10-net11-composition-trim": 0,
    "crest-net10-net11-composition-native": 0,
}
for name, code in expected.items():
    assert status.get(name) == code, (name, status.get(name), code)

sentinels = {
    "driver-net10": "P0_NPGSQL11_NET10_OK",
    "consumer-net10-runtime-red": "NU1202",
    "analyzer-net10": "CS9057",
    "retarget-net10-clean-provenance": "CS0246",
    "candidate-package-id-only-red": "NU5129",
    "probe-same-session-rollback": "P0_SAME_SESSION_ROLLBACK_OK",
    "probe-expired-transaction": "P0_EXPIRED_TRANSACTION_OK",
    "probe-external-connection": "P0_RED_EXTERNAL_CONNECTION",
    "consumer-native-external-red": "P0_RED_EXTERNAL_CONNECTION",
    "consumer-jit": "P0_PACKAGE_POSTGRESQL_OK",
    "consumer-native": "P0_PACKAGE_POSTGRESQL_OK",
    "candidate-native": "P0_PACKAGE_POSTGRESQL_OK",
    "composition-trim": "P0_CREST_NET10_CONTRACT_AND_GENERATOR_OK",
    "composition-native": "P0_CREST_NET10_CONTRACT_AND_GENERATOR_OK",
}
for name, marker in sentinels.items():
    assert marker in (logs / f"{name}.log").read_text(), (name, marker)
for name, count in (("core", 824), ("sourcegen", 278), ("integration", 727)):
    report = (logs / f"inherited-{name}.log").read_text()
    assert f"succeeded: {count}" in report and "failed: 0" in report and "skipped: 0" in report

# --- candidate package identity -------------------------------------------
packages = {f"CrestCreates.PalORM.{part}" for part in ("Core", "PostgreSql", "SourceGen")}

recorded_sha256 = {}
for line in (logs / "candidate-package-sha256.txt").read_text().splitlines():
    digest, path = line.split(maxsplit=1)
    recorded_sha256[Path(path).name] = digest

feed = root / "candidate-feed"
feed_files = sorted(feed.glob("*.nupkg"))
assert {p.name for p in feed_files} == {
    f"{name}.7.1.0-p0.6360a997.nupkg" for name in packages
}, [p.name for p in feed_files]

lock = json.loads((root / "candidate-consumer/packages.lock.json").read_text())
locked = lock["dependencies"]["net11.0"]
assert {name for name in locked if name.startswith("CrestCreates.")} == packages

for nupkg in feed_files:
    data = nupkg.read_bytes()
    sha256 = hashlib.sha256(data).hexdigest()
    assert sha256 == recorded_sha256.get(nupkg.name), (nupkg.name, "sha256", sha256)
    name = nupkg.name.rsplit(".7.1.0-p0.6360a997.nupkg", 1)[0]
    content_hash = base64.b64encode(hashlib.sha512(data).digest()).decode()
    assert locked[name]["resolved"] == "7.1.0-p0.6360a997", (name, locked[name]["resolved"])
    assert locked[name]["contentHash"] == content_hash, (name, "contentHash", content_hash)
    print("package", name, sha256)

assets = json.loads((root / "candidate-consumer/project.assets.json").read_text())
dependencies = assets["projectFileDependencyGroups"]["net11.0"]
assert {item.split()[0] for item in dependencies if item.startswith("CrestCreates.")} == packages
for key, value in sorted(assets["libraries"].items()):
    assert value["type"] == "package", (key, value["type"])
    assert not key.lower().startswith(("palorm.", "microsoft.entityframeworkcore", "freesql", "sqlsugar")), key

# --- native binaries: verify only when archived ---------------------------
native_sha256 = {}
for line in (logs / "native-sha256.txt").read_text().splitlines():
    digest, relative = line.split(maxsplit=1)
    native_sha256[relative] = digest
assert set(native_sha256) == {
    "native/Consumer",
    "candidate-native/Consumer",
    "composition-native/Consumer",
}, sorted(native_sha256)

archived_binaries = [root / relative for relative in native_sha256 if (root / relative).exists()]
if archived_binaries:
    assert len(archived_binaries) == len(native_sha256), archived_binaries
    for relative, digest in sorted(native_sha256.items()):
        data = (root / relative).read_bytes()
        assert data[:4] == b"\x7fELF", relative
        assert hashlib.sha256(data).hexdigest() == digest, relative
        print("native", relative)
else:
    print("native binaries not archived; sha256 recorded in logs/native-sha256.txt")

print("P0_LOCAL_EVIDENCE_OK")
