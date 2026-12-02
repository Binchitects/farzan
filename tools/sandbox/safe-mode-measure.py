# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""What the sandbox's jobs lean on, run as a job (docs/measurements/sandbox-safe-mode.md): each step ok or why not, and how long."""
import time, json, subprocess, os
t = {}
def step(name, f):
    s = time.time()
    try:
        f(); t[name] = f"ok {time.time()-s:.1f}s"
    except Exception as e:
        t[name] = f"FAILED {type(e).__name__}: {str(e)[:120]}"
def np_pd():
    import numpy as np, pandas as pd
    df = pd.DataFrame({"a": np.arange(1000), "b": np.random.rand(1000)}); df.to_csv("d.csv"); df.describe()
def plot():
    import matplotlib; matplotlib.use("Agg"); import matplotlib.pyplot as plt
    plt.plot([1, 2, 3]); plt.savefig("p.png")
def sym():
    import sympy as sp; x = sp.symbols("x"); assert sp.integrate(x**2, x) == x**3/3
def chem():
    from rdkit import Chem; from rdkit.Chem import Descriptors; Descriptors.MolWt(Chem.MolFromSmiles("CCO"))
def quantum():
    from qiskit import QuantumCircuit; from qiskit_aer import AerSimulator
    qc = QuantumCircuit(2); qc.h(0); qc.cx(0, 1); qc.measure_all(); AerSimulator().run(qc, shots=100).result()
def excel():
    import openpyxl; wb = openpyxl.Workbook(); wb.active["A1"] = 1; wb.save("w.xlsx")
def office():
    from docx import Document; d = Document(); d.add_paragraph("hi"); d.save("a.docx")
    subprocess.run(["soffice", "--headless", "--convert-to", "pdf", "a.docx"], check=True, capture_output=True, timeout=120)
    assert os.path.exists("a.pdf")
def media():
    from PIL import Image; Image.new("RGB", (10, 10)).save("i.jpg")
    subprocess.run(["ffmpeg", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=duration=1:size=64x64", "v.mp4"], check=True, timeout=60)
def duck():
    import duckdb; duckdb.sql("select 42").fetchall()
for name, f in [("numpy+pandas", np_pd), ("matplotlib", plot), ("sympy", sym), ("rdkit", chem), ("qiskit+aer", quantum), ("openpyxl", excel), ("docx->pdf (LibreOffice)", office), ("pillow+ffmpeg", media), ("duckdb", duck)]:
    step(name, f)
print(json.dumps(t, indent=1))
