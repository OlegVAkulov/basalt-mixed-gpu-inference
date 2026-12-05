# Hugging Face payloads

The Dataset card and static Space live in [dataset](dataset) and [space](space). This checkout provides reproducible staging without connecting an account. Generate both payloads using the actual Hugging Face account or organization namespace.

```powershell
python scripts/stage-hf.py --namespace OlegAkulov --out staging
```

The staging command copies an allowlist of public artifacts and writes `staging/github-links.md` with the exact links for both language READMEs. The Dataset card links to GitHub and the Space. The Space links back to GitHub and the Dataset. The Aquarium HTML is unchanged in both payloads. The Space demonstrates the archived result and the measured comparison independently of a Basalt server.

The [public Dataset](https://huggingface.co/datasets/OlegAkulov/basalt-mixed-gpu-benchmarks) uses the generated Dataset folder. The [public companion Space](https://huggingface.co/spaces/OlegAkulov/basalt-mixed-gpu-lab) uses the generated static Space folder. For a subsequent deployment, use a fine-grained token with write access to that specific Space and run `hf upload OlegAkulov/basalt-mixed-gpu-lab staging/basalt-mixed-gpu-lab --type space`. See the upstream [static Space documentation](https://huggingface.co/docs/hub/spaces-sdks-static) and [dataset card specification](https://huggingface.co/docs/hub/datasets-cards).
