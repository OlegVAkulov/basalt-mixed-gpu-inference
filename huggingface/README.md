# Hugging Face payloads

The Dataset card and static Space live in [dataset](dataset) and [space](space). This checkout provides reproducible staging without connecting an account. Generate both payloads using the actual Hugging Face account or organization namespace.

```powershell
python scripts/stage-hf.py --namespace YOUR_HF_NAMESPACE --out staging
```

The staging command copies an allowlist of public artifacts and writes `staging/github-links.md` with the exact links for both language READMEs. The Dataset card links to GitHub and the Space. The Space links back to GitHub and the Dataset. The Aquarium HTML is unchanged in both payloads. The Space demonstrates the archived result and the measured comparison independently of a Basalt server.

After the owner approves publication, create a Dataset named `basalt-mixed-gpu-benchmarks` and a Space named `basalt-mixed-gpu-lab` using the Static HTML SDK. Upload the generated folders, add the generated links to both GitHub READMEs and verify the link round trip and the hosted Dataset viewer. See the upstream [static Space documentation](https://huggingface.co/docs/hub/spaces-sdks-static) and [dataset card specification](https://huggingface.co/docs/hub/datasets-cards).
