#!/usr/bin/env bash
# Project 4: a DVC + MLflow tour, run on a GitHub runner.
# (no pipefail: several outputs are filtered with grep/head for the book)
set -eu
step() { printf '\n=== %s\n' "$*"; }
git config user.name "Asha Rao"; git config user.email "asha.rao@example.com"

step "1 init, remote, raw data"
dvc init -q
dvc remote add -d storage /tmp/dvc-storage
mkdir -p data/source && cp data/sample/customers.csv data/source/customers.csv
dvc add -q data/source/customers.csv
git add -A && git commit -q -m "p4: DVC with raw data"
dvc push -q && echo "remote objects: $(find /tmp/dvc-storage -type f | wc -l)"

step "2 dag"
dvc dag

step "3 first repro"
dvc repro 2>&1 | grep -E "^(Running stage|prepare|featurize|train|evaluate|Generating)"
git add -A && git commit -q -m "p4: first pipeline run"
dvc metrics show
sed -n '/^  train:/,/^  evaluate:/p' dvc.lock | grep -E '^  train:|md5|size' | head -n 6

step "4 change one parameter"
dvc status
sed -i 's/plan_dummies: true/plan_dummies: false/' params.yaml
dvc status
dvc repro 2>&1 | grep -E "^(Running stage|Stage '.*' didn't change|featurize|train|evaluate)"

step "5 params and metrics diff"
dvc params diff
dvc metrics diff
git commit -q -am "p4: without plan dummies"

step "6 plots"
dvc plots diff HEAD~1 HEAD -o /tmp/plots > /dev/null && ls /tmp/plots
head -n 3 reports/roc.csv

step "7 experiments"
for C in 0.001 0.01 0.1; do
  dvc exp run -q -S train.C=$C -S featurize.plan_dummies=true -n "c-$C" > /dev/null
  echo "experiment c-$C: $(cat reports/metrics.json)"
done
dvc exp show --md --only-changed --drop 'Created|State|Executor|data/|scripts/|models/|reports/roc'

step "8 apply and branch the best experiment"
best=$(dvc exp show --csv --only-changed --drop 'Created|State|Executor' \
  | python -c "import sys, pandas as pd; d = pd.read_csv(sys.stdin); \
d = d[d.iloc[:, 0].astype(str).str.startswith('c-')]; \
print(d.sort_values([c for c in d if c.endswith('auc')][0]).iloc[-1, 0])")
echo "best experiment: $best"
dvc exp apply "$best" > /dev/null && dvc metrics show
dvc exp branch "$best" exp-best > /dev/null && git branch --list 'exp-*'

step "9 MLflow runs"
python - <<'EOF'
import mlflow
runs = mlflow.search_runs(experiment_names=["p4-churn"], order_by=["metrics.auc DESC"])
print(runs[["tags.mlflow.runName", "params.C", "params.plan_dummies", "metrics.auc"]]
      .to_string(index=False))
EOF

step "10 register the champion"
python - <<'EOF'
import joblib, mlflow
from mlflow import MlflowClient
with mlflow.start_run(run_name="register-best"):
    info = mlflow.sklearn.log_model(joblib.load("models/model.joblib"), name="model",
                                    registered_model_name="churn")
client = MlflowClient()
client.set_registered_model_alias("churn", "champion", info.registered_model_version)
mv = client.get_model_version_by_alias("churn", "champion")
print(f"churn version {mv.version} has alias 'champion' (run {mv.run_id[:8]})")
EOF

step "11 push everything, collect garbage"
git add -A && git commit -q -m "p4: best experiment applied"
dvc push -q && echo "remote objects: $(find /tmp/dvc-storage -type f | wc -l)"
dvc gc -q -w -f && du -sh .dvc/cache | cut -f1

step "12 a fresh clone pulls data and outputs"
git clone -q . /tmp/fresh && cd /tmp/fresh
dvc pull -q && ls data/features models && dvc status
