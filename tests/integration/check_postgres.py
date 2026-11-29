"""Load the sample into PostgreSQL and compare SQL and pandas aggregates."""

import os

import pandas as pd
from sqlalchemy import create_engine, text

engine = create_engine(os.environ["DATABASE_URL"])
df = pd.read_csv("tests/fixtures/customers_sample.csv")
df.to_sql("customers", engine, index=False, if_exists="replace")

with engine.connect() as con:
    version = con.execute(text("select version()")).scalar().split(",")[0]
    sql = pd.read_sql(
        "select plan, round(avg(churned)::numeric, 3) as churn_rate "
        "from customers group by plan order by plan", con)
print(version)
print(sql.to_string(index=False))
expected = df.groupby("plan")["churned"].mean().round(3).sort_index()
assert sql.set_index("plan")["churn_rate"].astype(float).equals(expected.rename("churn_rate"))
print("SQL and pandas agree")
