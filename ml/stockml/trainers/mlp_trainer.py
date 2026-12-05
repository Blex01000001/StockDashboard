"""MLP (PyTorch)：銜接深度學習用。沒安裝 PyTorch 時整個類別標示為不可用，其餘功能不受影響。
資料處理：缺值先用訓練集中位數填補、再用訓練集平均與標準差標準化 (這兩組數字寫進 meta.json，C# 回測端送進模型前套用相同的處理)。
有 NVIDIA 顯卡 (CUDA) 時自動使用。
"""
from __future__ import annotations

from pathlib import Path
from typing import Any

import numpy as np

from .base import Trainer


class MlpTrainer(Trainer):
    key = "mlp"
    label = "MLP（PyTorch 神經網路）"

    @classmethod
    def available(cls):
        try:
            import torch  # noqa: F401
            return True, ""
        except ImportError:
            return False, "尚未安裝 PyTorch（見 ml/requirements.txt 最後的說明）"

    @classmethod
    def default_params(cls) -> dict[str, Any]:
        return {"hidden": "128,64", "dropout": 0.2, "learning_rate": 0.001, "weight_decay": 0.0001, "batch_size": 1024,
                "epochs": 60, "patience": 8, "seed": 42}

    @classmethod
    def param_help(cls) -> dict[str, str]:
        return {
            "hidden": "隱藏層大小，以逗號分隔 (例如 128,64 = 兩層)",
            "dropout": "Dropout 比例 (抑制過擬合)",
            "learning_rate": "Adam 學習率",
            "weight_decay": "權重衰減 (L2)",
            "batch_size": "每批樣本數",
            "epochs": "最多訓練幾輪",
            "patience": "驗證損失連續幾輪沒進步就停止",
            "seed": "隨機種子",
        }

    def _prep(self, x):
        x = np.where(np.isnan(x), self.fill, x)
        return ((x - self.mean) / self.std).astype("float32")

    def fit(self, x_train, y_train, x_valid, y_valid, feature_names, params, log=lambda msg: None):
        import torch
        from torch import nn

        p = {**self.default_params(), **params}
        torch.manual_seed(int(p["seed"]))
        np.random.seed(int(p["seed"]))
        self.feature_names = list(feature_names)
        with np.errstate(all="ignore"):
            self.fill = np.nan_to_num(np.nanmedian(x_train, axis=0), nan=0.0).astype("float32")
        filled = np.where(np.isnan(x_train), self.fill, x_train)
        self.mean = filled.mean(axis=0).astype("float32")
        self.std = np.where(filled.std(axis=0) < 1e-8, 1.0, filled.std(axis=0)).astype("float32")

        device = "cuda" if torch.cuda.is_available() else "cpu"
        log(f"使用 {device}")
        sizes = [len(feature_names)] + [int(s) for s in str(p["hidden"]).split(",") if s.strip()]
        layers: list[nn.Module] = []
        for a, b in zip(sizes[:-1], sizes[1:]):
            layers += [nn.Linear(a, b), nn.ReLU(), nn.Dropout(float(p["dropout"]))]
        layers.append(nn.Linear(sizes[-1], 1))
        self.net = nn.Sequential(*layers).to(device)

        xt = torch.tensor(self._prep(x_train)); yt = torch.tensor(y_train.astype("float32"))
        xv = torch.tensor(self._prep(x_valid)).to(device); yv = torch.tensor(y_valid.astype("float32")).to(device)
        opt = torch.optim.Adam(self.net.parameters(), lr=float(p["learning_rate"]), weight_decay=float(p["weight_decay"]))
        loss_fn = nn.BCEWithLogitsLoss()
        best, best_state, bad = float("inf"), None, 0
        self._curve: dict[str, list[float]] = {"train loss": [], "valid loss": []}
        batch = int(p["batch_size"])
        for epoch in range(int(p["epochs"])):
            self.net.train()
            order = torch.randperm(len(xt))
            total = 0.0
            for i in range(0, len(xt), batch):
                idx = order[i:i + batch]
                xb, yb = xt[idx].to(device), yt[idx].to(device)
                opt.zero_grad()
                loss = loss_fn(self.net(xb).squeeze(1), yb)
                loss.backward()
                opt.step()
                total += float(loss) * len(idx)
            self.net.eval()
            with torch.no_grad():
                v = float(loss_fn(self.net(xv).squeeze(1), yv))
            self._curve["train loss"].append(total / len(xt)); self._curve["valid loss"].append(v)
            if v < best - 1e-5:
                best, bad = v, 0
                best_state = {k: t.detach().cpu().clone() for k, t in self.net.state_dict().items()}
            else:
                bad += 1
                if bad >= int(p["patience"]):
                    break
        if best_state is not None:
            self.net.load_state_dict(best_state)
        self.net.cpu().eval()
        log(f"完成：{len(self._curve['valid loss'])} 輪")

    def predict_proba(self, x):
        import torch

        with torch.no_grad():
            return torch.sigmoid(self.net(torch.tensor(self._prep(x))).squeeze(1)).numpy()

    def training_curve(self):
        return getattr(self, "_curve", None)

    def export_onnx(self, path: Path, feature_names):
        import torch
        from torch import nn

        model = nn.Sequential(self.net, nn.Sigmoid()).eval()
        dummy = torch.zeros(1, len(feature_names))
        torch.onnx.export(model, dummy, str(path), input_names=["features"], output_names=["probability"],
                          dynamic_axes={"features": {0: "n"}, "probability": {0: "n"}}, opset_version=17, dynamo=False)
        return {"file": path.name, "input": "features", "output": "probability", "output_index": 0,
                "fill": [float(v) for v in self.fill], "mean": [float(v) for v in self.mean], "std": [float(v) for v in self.std]}
