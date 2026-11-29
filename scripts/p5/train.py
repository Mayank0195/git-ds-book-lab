"""Train one configuration and write metrics (and optionally the model).

Usage: python scripts/p5/train.py MODEL C MAX_DEPTH OUT_DIR
"""

import json
import sys
from pathlib import Path

import joblib
import pandas as pd
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import roc_auc_score
from sklearn.model_selection import train_test_split
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler
from sklearn.tree import DecisionTreeClassifier

model_name, C, depth, out = sys.argv[1], float(sys.argv[2]), int(sys.argv[3]), Path(sys.argv[4])
df = pd.read_csv("data/sample/customers.csv")
X = df[["monthly_spend", "tenure_months", "support_tickets"]].assign(
    tickets_per_year=df.support_tickets / (df.tenure_months / 12 + 1)
).join(pd.get_dummies(df.plan, prefix="plan", dtype=int))
X_tr, X_te, y_tr, y_te = train_test_split(X, df.churned, test_size=0.3, stratify=df.churned,
                                          random_state=7)
if model_name == "logreg":
    model = make_pipeline(StandardScaler(),
                          LogisticRegression(C=C, max_iter=1000, class_weight="balanced"))
else:
    model = DecisionTreeClassifier(max_depth=depth, random_state=0)
model.fit(X_tr, y_tr)
auc = round(float(roc_auc_score(y_te, model.predict_proba(X_te)[:, 1])), 4)
out.mkdir(parents=True, exist_ok=True)
result = {"model": model_name, "C": C, "max_depth": depth, "auc": auc, "n_train": len(X_tr)}
(out / "result.json").write_text(json.dumps(result) + "\n")
joblib.dump(model, out / "model.joblib")
print(json.dumps(result))
