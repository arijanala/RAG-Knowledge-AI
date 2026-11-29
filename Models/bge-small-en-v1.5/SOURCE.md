# BGE-small-en-v1.5 ONNX model

These files are the CPU int8 ONNX export of `BAAI/bge-small-en-v1.5`:

- `model_int8.onnx` — int8 quantized ONNX graph from `Xenova/bge-small-en-v1.5`
- `vocab.txt` — uncased BERT WordPiece vocabulary
- `config.json` — model metadata for reference only

Sources:

- https://huggingface.co/BAAI/bge-small-en-v1.5
- https://huggingface.co/Xenova/bge-small-en-v1.5/tree/main/onnx

The upstream model is licensed under the Apache License 2.0:
https://www.apache.org/licenses/LICENSE-2.0

Pooling is `[CLS]` (as defined by the upstream sentence-transformers config), followed by L2 normalization.
