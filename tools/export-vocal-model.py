#!/usr/bin/env python3
"""Convert Sangeun Kum's MIT-licensed singing voice model to ONNX.

Pass a SingingVoiceDetection checkout and an output path to this script.
Source: https://github.com/keums/SingingVoiceDetection
Requires h5py, NumPy and ONNX. The app itself does not need Python.
"""

import argparse
from pathlib import Path

import h5py
import numpy as np
import onnx
from onnx import TensorProto, helper, numpy_helper


def export(source, output):
    nodes, initializers = [], []

    def constant(name, values, dtype=np.float32):
        initializers.append(numpy_helper.from_array(np.asarray(values, dtype=dtype), name))
        return name

    def node(operation, name, *inputs, **attributes):
        nodes.append(helper.make_node(operation, inputs, [name], name=name, **attributes))
        return name

    # Match the training features with 75 overlapping frames and 80 Slaney mel bands.
    hann = 0.5 - 0.5 * np.cos(2 * np.pi * np.arange(1024) / 1024)
    stft = node("STFT", "stft", "audio", constant("hop", 160, np.int64),
                constant("hann", hann), constant("fft_size", 1024, np.int64), onesided=1)
    squared = node("Mul", "square", stft, stft)
    power = node("ReduceSum", "power", squared, constant("spectral_axis", [-1], np.int64), keepdims=0)

    log_step = np.log(6.4) / 27
    mel_edges = np.linspace(0, 15 + np.log(8) / log_step, 82)
    hz = np.where(mel_edges < 15, mel_edges * (200 / 3), 1000 * np.exp(log_step * (mel_edges - 15)))
    frequencies = np.linspace(0, 8000, 513)[:, None]
    rising = (frequencies - hz[:-2]) / (hz[1:-1] - hz[:-2])
    falling = (hz[2:] - frequencies) / (hz[2:] - hz[1:-1])
    filters = np.maximum(0, np.minimum(rising, falling)) * 2 / (hz[2:] - hz[:-2])
    mel = node("MatMul", "spectrogram", power, constant("mel_filters", filters))
    log_mel = node("Log", "log", node("Clip", "min_power", mel, constant("floor", 1e-10)))
    db = node("Mul", "db", log_mel, constant("natural_log_to_db", 10 / np.log(10)))

    # Normalize each window to its own peak so inference can stop once it finds a vocal.
    peak = node("ReduceMax", "peak", db, constant("feature_axes", [1, 2], np.int64), keepdims=1)
    relative = node("Sub", "relative_db", db, peak)
    clipped = node("Clip", "clipped", relative, constant("min_db", -80))
    mean = constant("mean", np.load(source / "x_data_mean_svad_75.npy").reshape(1, 75, 80))
    std = constant("std", np.load(source / "x_data_std_svad_75.npy").reshape(1, 75, 80) + 0.0001)
    feature = node("Div", "normalized", node("Sub", "centered", clipped, mean), std)
    layer = node("Unsqueeze", "patch", feature, constant("channel_axis", [1], np.int64))

    with h5py.File(source / "weights" / "SVAD_CNN_ML.hdf5") as weights:
        def convolution(input_layer, name, index):
            group = weights[f"{name}/{name}"]
            bn = weights[f"batch_normalization_{index}/batch_normalization_{index}"]
            scale = np.asarray(bn["gamma:0"]) / np.sqrt(np.asarray(bn["moving_variance:0"]) + 0.001)
            kernel = np.asarray(group["kernel:0"]).transpose(3, 2, 0, 1) * scale[:, None, None, None]
            bias = np.asarray(bn["beta:0"]) + (np.asarray(group["bias:0"]) - np.asarray(bn["moving_mean:0"])) * scale
            # Store kernels in half precision and use float32 inference on the CPU.
            packed = constant(name + "_kernel", kernel, np.float16)
            weight = node("Cast", name + "_f32", packed, to=TensorProto.FLOAT)
            convolved = node("Conv", name, input_layer, weight, constant(name + "_bias", bias), auto_pad="SAME_UPPER")
            return node("LeakyRelu", name + "_relu", convolved, alpha=0.01)

        def pool(input_layer, name, size):
            return node("MaxPool", name, input_layer, kernel_shape=[size, size], strides=[size, size])

        layers = []
        for i in range(1, 5):
            layer = convolution(layer, f"conv{i}_1", i * 2 - 1)
            layer = convolution(layer, f"conv{i}_2", i * 2)
            layer = pool(layer, f"pool{i}", 3 if i == 1 else 2)
            scale = 2 ** (4 - i)
            layers.append(pool(layer, f"extra_pool{i}", scale) if scale > 1 else layer)

        layer = node("Concat", "multiscale", *layers, axis=1)
        layer = convolution(layer, "conv1x1_1", 9)
        layer = convolution(layer, "conv1x1_2", 10)

    pooled = node("GlobalAveragePool", "pool", layer)
    logits = node("Flatten", "logits", pooled)
    probability = node("Sigmoid", "voice_probability", logits)
    node("Squeeze", "voice_score", probability, constant("score_axis", [1], np.int64))
    graph = helper.make_graph(
        nodes, "Singing Voice Detection",
        [helper.make_tensor_value_info("audio", TensorProto.FLOAT, [1, 12864, 1])],
        [helper.make_tensor_value_info("voice_score", TensorProto.FLOAT, [1])],
        initializer=initializers,
    )
    model = helper.make_model(
        graph, opset_imports=[helper.make_opsetid("", 18)], ir_version=9,
        producer_name="Aertonn (adapted from Sangeun Kum's SVAD)",
    )
    onnx.checker.check_model(model)
    onnx.save(model, output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    export(args.source, args.output)
