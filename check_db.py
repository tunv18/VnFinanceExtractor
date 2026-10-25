import sqlite3

conn = sqlite3.connect('data/extracted/vnfinance_data.db')
rows = conn.execute("SELECT ticker, year, quarter, net_revenue, pat FROM income_statements WHERE ticker='HAH'").fetchall()
print(f"HAH rows count: {len(rows)}")
for r in rows:
    print(" ", r)
