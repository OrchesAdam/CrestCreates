import os
from pathlib import Path
from xml.etree import ElementTree as ET
from zipfile import ZipFile

feed = Path(os.environ["P0_DIR"]) / "candidate-feed"
version = "7.1.0-p0.6360a997"
for component in ("Core", "PostgreSql", "SourceGen"):
    identity = f"CrestCreates.PalORM.{component}"
    with ZipFile(feed / f"{identity}.{version}.nupkg") as package:
        names = set(package.namelist())
        assert {"LICENSE/LICENSE", "README.md", f"{identity}.nuspec"} <= names
        metadata = ET.fromstring(package.read(f"{identity}.nuspec")).find("{*}metadata")
        assert metadata.findtext("{*}id") == identity
        assert metadata.findtext("{*}version") == version
        assert metadata.findtext("{*}license") == "Apache-2.0"
        assert metadata.find("{*}repository").get("url") == "https://github.com/OrchesAdam/PalORM.git"
        assert metadata.find("{*}repository").get("commit") == "6360a997b1a8e760eb1684453b8e686c40138697"
        dependencies = {d.get("id"): d.get("version") for d in metadata.findall(".//{*}dependency")}
        if component == "SourceGen":
            assert dependencies == {}
            assert "analyzers/dotnet/cs/PalORM.SourceGen.dll" in names
            assert "buildTransitive/CrestCreates.PalORM.SourceGen.targets" in names
            assert not any(n.startswith("lib/") for n in names)
        else:
            assert f"lib/net11.0/PalORM.{component}.dll" in names
            if component == "PostgreSql":
                assert dependencies == {"CrestCreates.PalORM.Core": version, "Npgsql": "11.0.0"}
            else:
                assert dependencies == {}
        print(identity, version, dependencies, "OK")
