"""高精度の読み取りの部品 read/koppe-read.onnx を作る。

国立国会図書館の NDLOCR-Lite v2.0（CC BY 4.0、https://github.com/ndl-lab/ndlocr-lite）の
文字列認識モデルに、次の変更を加える。読み取りの結果は変わらない。
- 計算の途中で変わらない部分を、先に計算しておく（読み込みが速くなる）
- 数値を半分の細かさ（16ビット）でしまう（大きさが半分になる）
- 答えを「文字の番号」と「確かさ」だけにする
- 文字の表と出典を、ファイルの中に入れる

使い方: pip install ndlocr-lite onnx のあと、python tools/make_read_model.py
"""
import os
import pathlib
import sys
import urllib.request

import numpy as np
import onnx
import onnxruntime
from onnx import TensorProto, helper, numpy_helper
from yaml import safe_load

SOURCE = "https://lab.ndl.go.jp/dataset/ndlocr-lite/onnx/v2/parseq-ndl-24x384-50-tiny-278epoch-261124.onnx"
CREDIT = ("NDLOCR-Lite v2.0（国立国会図書館）の文字列認識モデルを、koppe 用に変換したもの。"
          "CC BY 4.0 https://creativecommons.org/licenses/by/4.0/ 元: https://github.com/ndl-lab/ndlocr-lite")
out = pathlib.Path(__file__).parent.parent / "read" / "koppe-read.onnx"
out.parent.mkdir(exist_ok=True)

urllib.request.urlretrieve(SOURCE, "source.onnx")
model = onnx.load("source.onnx")
answer = model.graph.output[0].name
model.graph.node.extend([
    helper.make_node("ArgMax", [answer], ["ids"], axis=2, keepdims=0),
    helper.make_node("Softmax", [answer], ["soft"], axis=2),
    helper.make_node("ReduceMax", ["soft"], ["sure"], axes=[2], keepdims=0),
])
del model.graph.output[:]
model.graph.output.extend([
    helper.make_tensor_value_info("ids", TensorProto.INT64, None),
    helper.make_tensor_value_info("sure", TensorProto.FLOAT, None),
])
onnx.save(model, "marked.onnx")

options = onnxruntime.SessionOptions()
options.graph_optimization_level = onnxruntime.GraphOptimizationLevel.ORT_ENABLE_BASIC
options.optimized_model_filepath = "folded.onnx"
onnxruntime.InferenceSession("marked.onnx", options, providers=["CPUExecutionProvider"])
model = onnx.load("folded.onnx")

# Windows が知らない領域の宣言を外す
known = [o for o in model.opset_import if o.domain == ""]
assert all(n.domain == "" for n in model.graph.node)
del model.opset_import[:]
model.opset_import.extend(known)

weights, casts = [], []
for weight in model.graph.initializer:
    value = numpy_helper.to_array(weight)
    if value.dtype == np.float32 and value.size > 256:
        weights.append(numpy_helper.from_array(value.astype(np.float16), weight.name + "_half"))
        casts.append(helper.make_node("Cast", [weight.name + "_half"], [weight.name], to=TensorProto.FLOAT))
    else:
        weights.append(weight)
del model.graph.initializer[:]
model.graph.initializer.extend(weights)
nodes = list(model.graph.node)
del model.graph.node[:]
model.graph.node.extend(casts + nodes)

table = next(p for p in (pathlib.Path(d) / "config" / "NDLmoji.yaml" for d in sys.path) if p.exists())
chars = safe_load(table.read_text(encoding="utf-8"))["model"]["charset_train"]
helper.set_model_props(model, {"chars": "\n".join(chars), "credit": CREDIT})
onnx.checker.check_model(model)
onnx.save(model, out)
for name in ("source.onnx", "marked.onnx", "folded.onnx"):
    os.remove(name)
print(out, out.stat().st_size // 1024, "KB", len(chars), "文字")
