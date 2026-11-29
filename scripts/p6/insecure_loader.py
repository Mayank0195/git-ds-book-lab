"""DELIBERATELY INSECURE examples for Project 6 — never use these patterns."""

import pickle
import subprocess

import yaml


def load_model(path):
    with open(path, "rb") as f:
        return pickle.load(f)            # executes code embedded in the file


def load_config(path):
    with open(path) as f:
        return yaml.load(f, Loader=yaml.Loader)   # can construct arbitrary objects


def export_report(name):
    subprocess.run(f"tar czf reports/{name}.tgz reports/", shell=True)   # shell injection


DB_PASSWORD = "lab-not-a-real-password"     # hard-coded secret (fake)
