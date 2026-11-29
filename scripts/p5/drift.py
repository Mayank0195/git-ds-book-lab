"""Population stability index (PSI) per feature between a reference and a current sample."""

import numpy as np
import pandas as pd

df = pd.read_csv("data/sample/customers.csv").sort_values("signup_date")
ref, cur = df.iloc[: len(df) // 2], df.iloc[len(df) // 2:]   # older vs newer customers


def psi(a: pd.Series, b: pd.Series, bins: int = 10) -> float:
    edges = np.unique(np.quantile(a, np.linspace(0, 1, bins + 1)))
    pa = np.histogram(a, edges)[0] / len(a) + 1e-6
    pb = np.histogram(b.clip(edges[0], edges[-1]), edges)[0] / len(b) + 1e-6
    return float(np.sum((pb - pa) * np.log(pb / pa)))


for col in ["monthly_spend", "tenure_months", "support_tickets"]:
    value = psi(ref[col], cur[col])
    level = "warning" if value > 0.2 else "notice"
    print(f"{col}: PSI={value:.3f}")
    print(f"::{level} title=Drift {col}::PSI {value:.3f} (older vs newer customers)")
