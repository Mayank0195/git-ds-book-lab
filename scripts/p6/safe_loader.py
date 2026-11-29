"""Safer equivalents of the patterns in insecure_loader.py."""

import os
import subprocess
import tarfile
from pathlib import Path

import yaml


def load_config(path):
    with open(path) as f:
        return yaml.safe_load(f)                     # plain data only


def export_report(name):
    with tarfile.open(f"reports/{Path(name).name}.tgz", "w:gz") as tar:   # no shell
        tar.add("reports")


def git_commit_id():
    return subprocess.run(["git", "rev-parse", "HEAD"], capture_output=True,
                          text=True, check=True).stdout.strip()   # argument list, no shell


DB_PASSWORD = os.environ.get("DB_PASSWORD")       # from the environment / a secret store
# Models: load with skops (skops.io.load with trusted types) or ONNX instead of pickle,
# or verify a signature (below) before unpickling a file from outside.
