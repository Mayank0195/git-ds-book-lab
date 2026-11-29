"""Run the book's T-SQL examples against SQL Server (in a container on a runner).

Usage: python sqlrun.py JOB.json DATAFOLDER
The job holds "setup" (T-SQL batches that create the database and tables),
"loads" ({table: csv file}) and "items" ([{id, sql}]). Each item's result sets
are printed as one line:  @@R <id> <base64 JSON>
"""
import base64
import csv
import datetime as dt
import decimal
import json
import re
import sys
import time

import pymssql


def emit(item_id, obj):
    print("@@R", item_id, base64.b64encode(json.dumps(obj, default=str).encode()).decode(), flush=True)


def val(v):
    if isinstance(v, decimal.Decimal):
        return float(v) if v != v.to_integral_value() else int(v)
    if isinstance(v, (dt.datetime,)):
        return v.strftime("%Y-%m-%d" if v.time() == dt.time() else "%Y-%m-%d %H:%M:%S")
    if isinstance(v, dt.date):
        return v.isoformat()
    return v


def connect(db="master"):
    for _ in range(60):
        try:
            return pymssql.connect(server="localhost", user="sa", password="Lab-only-Passw0rd!",
                                   database=db, autocommit=True)
        except Exception:
            time.sleep(3)
    raise SystemExit("SQL Server did not start")


def main():
    job = json.load(open(sys.argv[1]))
    folder = sys.argv[2]
    conn = connect()
    cur = conn.cursor()
    for batch in job["setup"]:
        cur.execute(batch)
    conn.close()
    conn = connect(job["database"])
    cur = conn.cursor()
    for table, fname in job["loads"].items():
        with open(f"{folder}/{fname}", newline="", encoding="utf-8") as f:
            rows = list(csv.reader(f))
        header, body = rows[0], rows[1:]
        cols = ", ".join(f"[{c}]" for c in header)
        marks = ", ".join(["%s"] * len(header))
        data = [tuple(None if x == "" else x for x in r) for r in body]
        cur.executemany(f"INSERT INTO {table} ({cols}) VALUES ({marks})", data)
        print(f"loaded {len(data)} rows into {table}", flush=True)
    cur.execute("SELECT @@VERSION")
    emit("sql:version", {"version": cur.fetchone()[0].split("\n")[0].strip()})
    for item in job["items"]:
        try:
            sets = []
            # batches separated by GO lines, as in SSMS
            for batch in re.split(r"(?im)^\s*GO\s*;?\s*$", item["sql"]):
                if not batch.strip():
                    continue
                cur.execute(batch)
                while True:
                    if cur.description:
                        cols = [d[0] for d in cur.description]
                        allrows = cur.fetchall()
                        sets.append({"cols": cols, "rows": [[val(v) for v in r] for r in allrows[:200]],
                                     "count": len(allrows)})
                    if not cur.nextset():
                        break
            emit(item["id"], {"sets": sets})
        except Exception as e:  # noqa: BLE001 - report the server's message
            msg = e.args[1].decode(errors="replace") if len(e.args) > 1 and isinstance(e.args[1], bytes) else str(e)
            emit(item["id"], {"error": msg.split("DB-Lib error")[0].strip()})
            conn = connect(job["database"])
            cur = conn.cursor()


if __name__ == "__main__":
    main()
