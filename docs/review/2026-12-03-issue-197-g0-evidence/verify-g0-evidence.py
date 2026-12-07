import hashlib
import json
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

root = Path(__file__).resolve().parent
logs = root / "logs"


def read(name: str) -> str:
    return (logs / name).read_text()


def need(name: str, marker: str) -> None:
    assert marker in read(name), (name, marker)


# composition-g0: net11 contracts + frozen packages, trim and native
for name in ("composition-g0-trim.log", "composition-g0-native.log"):
    need(name, "P0_CREST_NET11_CONTRACT_AND_GENERATOR_OK")
    need(name, "P0_PACKAGE_POSTGRESQL_OK")

# candidate-g0: independent package consumption, JIT and native
need("candidate-g0-jit.log", "P0_PACKAGE_POSTGRESQL_OK")
need("candidate-g0-native.log", "P0_PACKAGE_POSTGRESQL_OK")
for line in read("candidate-g0-package-contents.log").splitlines():
    assert line.endswith("OK"), line

# aggregate suite outputs
assert "COMPOSITION_G0_OK" in read("composition-g0-run.txt")
assert "CANDIDATE_G0_OK" in read("candidate-g0-run.txt")
assert "PROBES_G0_OK" in read("probes-g0-run.txt")

# P1 probes: markers and exit codes, JIT and native
need("probe-jit-external.err", "P0_RED_EXTERNAL_CONNECTION")
need("probe-native-external.err", "P0_RED_EXTERNAL_CONNECTION")
need("probe-jit-rollback.log", "P0_SAME_SESSION_ROLLBACK_OK")
need("probe-native-rollback.log", "P0_SAME_SESSION_ROLLBACK_OK")
need("probe-jit-expired.log", "P0_EXPIRED_TRANSACTION_OK")
need("probe-native-expired.log", "P0_EXPIRED_TRANSACTION_OK")
status = dict(line.split("\t") for line in read("probe-status.tsv").splitlines())
expected = {
    "jit-external-connection": "10",
    "jit-same-session-rollback": "0",
    "jit-expired-transaction": "0",
    "jit-unknown-control": "2",
    "native-external-connection": "10",
    "native-same-session-rollback": "0",
    "native-expired-transaction": "0",
    "native-unknown-control": "2",
}
assert status == expected, status

# environment identity
assert "11.0.100" in read("sdk-version.txt")
assert "16.16" in read("logs-g0-pg-version.txt")
assert "ELF 64-bit" in read("composition-g0-native-file.log")
assert "ELF 64-bit" in read("candidate-g0-native-file.log")

# frozen package hashes match the archived nupkgs
hashes = {}
for line in (root / "packages" / "logs-g0-package-sha256.txt").read_text().splitlines():
    digest, path = line.split()
    hashes[Path(path).name] = digest
assert len(hashes) == 3, hashes
for nupkg in sorted((root / "packages").glob("*.nupkg")):
    assert hashlib.sha256(nupkg.read_bytes()).hexdigest() == hashes[nupkg.name], nupkg.name

# nupkg payload bound to the frozen commit (G-4)
for nupkg in sorted((root / "packages").glob("*.nupkg")):
    with zipfile.ZipFile(nupkg) as z:
        (nuspec_name,) = [n for n in z.namelist() if n.endswith(".nuspec")]
        nuspec = ET.fromstring(z.read(nuspec_name))
    ns = nuspec.tag.split("}")[0].lstrip("{")
    meta = nuspec.find(f"{{{ns}}}metadata")
    repo = meta.find(f"{{{ns}}}repository")
    assert repo is not None, nupkg.name
    assert repo.get("commit") == "f311974924febc56ca31df6a29b11dfe6b6ab76b", nupkg.name
    assert repo.get("url") == "https://github.com/OrchesAdam/PalORM.git", nupkg.name
    assert meta.find(f"{{{ns}}}version").text == "7.1.0-crest.1", nupkg.name

# two UpstreamPgSmoke.cs fixtures must be byte-identical (G-5)
smoke = [root / "consumers" / d / "UpstreamPgSmoke.cs"
         for d in ("composition-g0", "candidate-consumer-g0")]
smoke_hashes = {hashlib.sha256(p.read_bytes()).hexdigest() for p in smoke}
assert smoke_hashes == {"1fa30a096cff6c9cae6a7e7f6f2c1852f12838a7e7c8c9e0c955a431603b02d1"}, smoke_hashes

# fork remote refs: frozen branch, annotated tag, untouched main
remote = read("fork-g0-ls-remote.txt").splitlines()
assert [h for h, r in (line.split("\t") for line in remote) if r == "refs/heads/crest/freeze-7.1.0-crest.1"] \
    == ["f311974924febc56ca31df6a29b11dfe6b6ab76b"]
assert [h for h, r in (line.split("\t") for line in remote) if r == "refs/tags/crest/7.1.0-crest.1"] \
    == ["217b03c22e62d3f862531a2999683b90d602d81a"]
assert [h for h, r in (line.split("\t") for line in remote) if r == "refs/heads/main"] \
    == ["6360a997b1a8e760eb1684453b8e686c40138697"]
assert "3 files changed" in read("freeze-diff-g0.stat.txt")

# SBOM identity
sbom_hash = (root / "sbom" / "sbom-manifest-sha256.txt").read_text().split()[0]
assert hashlib.sha256((root / "sbom" / "manifest.spdx.json").read_bytes()).hexdigest() == sbom_hash
manifest = json.loads((root / "sbom" / "manifest.spdx.json").read_text())
assert manifest["spdxVersion"] == "SPDX-2.2"

# upstream red-gate root causes recorded, gates not disabled
memo = (root / "upstream-ci-failures-g0.md").read_text()
assert "GH_TOKEN" in memo and "NU1109" in memo

# G0-1 known red on the frozen tag: archived raw log, pinned reproduction
snap = read("snapshot-tests-f3119749.log")
assert "# head: f311974924febc56ca31df6a29b11dfe6b6ab76b" in snap
assert "# branch: detached@crest/7.1.0-crest.1" in snap
assert "# start:" in snap and "# end:" in snap
assert "# cmd:" in snap and "test/PalORM.SourceGen.Tests" in snap
assert "GeneratedSources_MatchCommittedSnapshots" in snap
assert "总计: 278" in snap and "失败: 1" in snap and "成功: 277" in snap
assert "# exit: 2" in snap
assert snap.count("生成物偏离基线") == 22, snap.count("生成物偏离基线")
assert snap.count('GeneratedCode("PalORM.SourceGen", "7.1.0-crest.1")') == 22
assert 'GeneratedCode("PalORM.SourceGen", "7.1.0")' in snap

print("P0_G0_EVIDENCE_OK")
