# 📚 DocGenerator POC

> **Ever felt the pain of outdated documentation, slow onboarding, and knowledge loss when team members move on?**  
> Teams waste hours deciphering legacy code, maintain stale docs, and struggle with knowledge transfer.  

### 💡 What we solved
- 40–50% developer onboarding time lost decoding legacy code  
- Manual docs that quickly go stale  
- Knowledge transfer bottlenecks & delayed releases  

### ⚡ How we solved it
- **DocGenerator** built with **.NET Core + Azure OpenAI GPT-4 (ChatGPT) + Azure DevOps**  
- Auto-creates Architecture.md, README.md & PlantUML diagrams on every pull request  
- Pipeline-driven, cost-effective, secure — docs versioned alongside code  

### 🎯 Impact
- 70% faster onboarding  
- Quicker reviews & approvals  
- Hundreds of developer hours saved annually  

## 🤖 The Backbone — Azure OpenAI (ChatGPT)

This POC uses **Azure OpenAI GPT-4 (ChatGPT)** as the core engine to parse and understand your .NET codebase, then generate human-readable documentation, 
Architecture.md and even PlantUML diagrams.  
By running it locally or inside your pipeline you bring ChatGPT’s language generation power right next to your code.

> ⚠️ **Model requirements:** You need an Azure OpenAI resource with a GPT-4 (or GPT-35-Turbo) deployment.  
> Set your endpoint, deployment name and key in environment variables or `dotnet user-secrets`.

## 📝 About this project

This repo contains a **POC DocGenerator** showing how any team can:

- 📝 Auto-generate Architecture.md, README.md & PlantUML diagrams on every pull request  
- 🔄 Bring documentation into the same pipeline as code — no more manual triggers or stale docs  
- 🌐 Work across cloud providers and languages — a concept, not a locked-in product  

### 🗂️ Solution structure

```text
SolutionRoot/
│   WebUI_Client.sln
│   .gitignore
├── DocGenerator/   ← core doc-generation project
└── WebUI_Client/   ← demo UI project

Keep this structure if you fork the repo so DocGenerator can discover your projects correctly.
```

## 🚀 Running locally

```bash
git clone https://github.com/rohitmanhas02/docgenerator-poc.git
cd docgenerator-poc
dotnet build
# set env vars or dotnet user-secrets for Azure OpenAI / AAD
dotnet run --project DocGenerator
```
Output will be generated under doc-output/.

⚠️ Security warning: Do not commit real API keys or client secrets.
Use environment variables, Azure Key Vault, or pipeline secret variables.

## 🛠️ Azure DevOps Pipeline (Classic UI)

We used a Classic Pipeline (GUI). Anyone can follow these steps:

## 1️⃣ Create pipeline
- Azure DevOps → Pipelines → New pipeline → choose your repo
- Click Use the classic editor (lower link)
- Select branch (e.g., main) → Start with an empty job

## 2️⃣ Agent pool
windows-latest (Hosted Windows) — matches our dev environment

## 3️⃣ Add tasks (order matters):
- Use .NET SDK (UseDotNet@2) — version 8.x
- NuGet restore or let build restore automatically
- Restore & Build (PowerShell):
    dotnet restore
    dotnet build --configuration Release
- Run DocGenerator (PowerShell): inline script to run DocGenerator; pass secrets via env vars from pipeline variable group
- Publish artifacts: publish doc-output/ as artifact named doc-output

## 4️⃣ Variables / Secrets
- Pipelines → Library → Variable groups → add your Azure OpenAI keys (mark as secret)
   - AZURE_OPENAI_ENDPOINT
   - AZURE_OPENAI_KEY
   - AZURE_OPENAI_DEPLOYMENT
- Link the variable group to your pipeline

## On every run the pipeline builds, runs DocGenerator, and uploads docs as artifacts.

## 🖼️ PlantUML diagrams
- To render architecture.puml:
  - Paste its content into https://www.plantuml.com/plantuml/  → download PNG
  - Or use VS Code + PlantUML extension for live preview

## 🖼️ Screenshots & Reference Guide
 - I’ve included screenshots of the repo, Azure DevOps pipeline, and the PowerShell script used to run DocGenerator in the docs/ folder.
 - [⬇️ Direct Download](https://github.com/rohitmanhas02/docgenerator-poc/raw/main/docs/DocGeneratorReference.docx)

## 🔬 Experiment & Extend
- Replace WebUI_Client with your own app; keep the structure
- Extend DocGenerator for your conventions (extra metadata, formatting)
- Hook into GitHub Actions or other CI/CD systems instead of Azure DevOps if you prefer

## 🔒 Security
- No real secrets are committed.
- Use environment variables or Key Vault. Rotate keys immediately if leaked.

## Remember: this is a POC — adapt it responsibly for production.
