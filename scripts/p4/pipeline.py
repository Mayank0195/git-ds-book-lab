"""Stages of the P4 pipeline: prepare, featurize, train, evaluate.

Usage: python scripts/p4/pipeline.py STAGE   (parameters come from params.yaml)
"""

import json
import sys
from pathlib import Path

import joblib
import pandas as pd
import yaml
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import roc_auc_score, roc_curve
from sklearn.model_selection import train_test_split
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler
from sklearn.tree import DecisionTreeClassifier

P = yaml.safe_load(Path("params.yaml").read_text())


def prepare() -> None:
    df = pd.read_csv("data/source/customers.csv")
    p = P["prepare"]
    tr, te = train_test_split(df, test_size=p["test_size"], stratify=df.churned,
                              random_state=p["seed"])
    Path("data/prepared").mkdir(parents=True, exist_ok=True)
    tr.to_csv("data/prepared/train.csv", index=False)
    te.to_csv("data/prepared/test.csv", index=False)
    print(f"prepare: {len(tr)} train / {len(te)} test rows")


def featurize() -> None:
    Path("data/features").mkdir(parents=True, exist_ok=True)
    for part in ("train", "test"):
        df = pd.read_csv(f"data/prepared/{part}.csv")
        X = df[["monthly_spend", "tenure_months", "support_tickets"]].copy()
        X["tickets_per_year"] = df.support_tickets / (df.tenure_months / 12 + 1)
        if P["featurize"]["plan_dummies"]:
            X = X.join(pd.get_dummies(df.plan, prefix="plan", dtype=int))
        X["churned"] = df.churned
        X.to_csv(f"data/features/{part}.csv", index=False)
    print(f"featurize: {X.shape[1] - 1} features")


def train() -> None:
    t = P["train"]
    df = pd.read_csv("data/features/train.csv")
    X, y = df.drop(columns="churned"), df.churned
    if t["model"] == "logreg":
        clf = LogisticRegression(C=t["C"], max_iter=1000, class_weight="balanced")
        model = make_pipeline(StandardScaler(), clf)
    else:
        model = DecisionTreeClassifier(max_depth=t["max_depth"], random_state=0)
    model.fit(X, y)
    Path("models").mkdir(exist_ok=True)
    joblib.dump(model, "models/model.joblib")
    print(f"train: {t['model']} fitted on {len(X)} rows")


def evaluate() -> None:
    import mlflow

    df = pd.read_csv("data/features/test.csv")
    X, y = df.drop(columns="churned"), df.churned
    proba = joblib.load("models/model.joblib").predict_proba(X)[:, 1]
    auc = round(float(roc_auc_score(y, proba)), 4)
    Path("reports").mkdir(exist_ok=True)
    Path("reports/metrics.json").write_text(json.dumps({"auc": auc}) + "\n")
    fpr, tpr, _ = roc_curve(y, proba)
    pd.DataFrame({"fpr": fpr.round(4), "tpr": tpr.round(4)}).to_csv("reports/roc.csv",
                                                                    index=False)
    mlflow.set_experiment("p4-churn")
    with mlflow.start_run(run_name=f"C={P['train']['C']}"):
        mlflow.log_params({**P["train"], **P["featurize"]})
        mlflow.log_metric("auc", auc)
    print(f"evaluate: auc={auc}")


if __name__ == "__main__":
    {"prepare": prepare, "featurize": featurize, "train": train, "evaluate": evaluate}[
        sys.argv[1]]()
