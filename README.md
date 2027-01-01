# TNagy.PipelineRunner

Run GitHub Actions and Azure Pipelines files on your own machine, on the host or in Docker, without contacting GitHub or Azure DevOps.

TNagy.PipelineRunner parses a pipeline file, works out the job order and conditions, and executes the steps. New CI/CD formats, step handlers and execution backends can be added as plugins.

## Features

- Reads GitHub Actions workflows, Azure Pipelines YAML, and declarative Jenkinsfiles.
- Runs jobs locally or in a Docker container (one container per job).
- Honours job dependencies (`needs`, `dependsOn`), `if` / `condition`, and `continue-on-error`.
- Expands `${{ }}` expressions and Azure `$(VAR)` macros.
- Dry runs, single-job runs, and command-line variables and secrets.
- Extensible through `IPipelineProvider`, `IStepHandler` and `IExecutionBackend`.

## Build and test

```bash
dotnet build TNagy.PipelineRunner.slnx
dotnet test TNagy.PipelineRunner.slnx
```

## NuGet packages

The solution produces one package, `TNagy.PipelineRunner`, packed as a .NET tool with the command `pipeline-runner`.

```bash
dotnet pack src/TNagy.PipelineRunner -c Release -o artifacts/nuget -p:BuildNumber=<build number>
```

The version is `0.0.0.<BuildNumber>`. `BuildNumber` defaults to `0`, so pass your CI build number to get a distinct version. Install the tool from the local folder:

```bash
dotnet tool install --global --add-source artifacts/nuget TNagy.PipelineRunner --version 0.0.0.<build number>
pipeline-runner examples/azure/azure-pipelines.yml --dry-run
```

## Usage

```bash
# Run a GitHub workflow on the host
dotnet run --project src/TNagy.PipelineRunner -- examples/github/.github/workflows/ci.yml

# Run an Azure pipeline in Docker
dotnet run --project src/TNagy.PipelineRunner -- examples/azure/azure-pipelines.yml --backend docker --image ubuntu:24.04

# Show the plan without running anything; run one job and its dependencies
dotnet run --project src/TNagy.PipelineRunner -- examples/azure/azure-pipelines.yml --dry-run
dotnet run --project src/TNagy.PipelineRunner -- examples/github/.github/workflows/ci.yml --job build
```

| Option | Meaning |
| --- | --- |
| `--provider github\|azure\|jenkins` | Parser to use. Default: detected from the file content. |
| `--backend local\|docker` | Where jobs run. Default: `local`. |
| `--image <image>` | Container image for Docker jobs. Default: `ubuntu:24.04`. A `container:` in the pipeline overrides it. |
| `--workspace <dir>` | Repository root. Default: the parent of `.github/workflows`, otherwise the pipeline file's folder. |
| `--job <id>` | Run only this job and the jobs it depends on. Azure job ids are `Stage.Job`. |
| `--var NAME=VALUE` | Variable; overrides pipeline and job variables. Repeatable. |
| `--secret NAME=VALUE` | Value for `${{ secrets.NAME }}`. Repeatable. |
| `--dry-run` | Print the plan only. |
| `--plugins <dir>` | Folder of extension assemblies. Default: `plugins` next to the executable. |
| `--list` | List registered providers, backends and step handlers. |
| `--verbose` | Also log debug messages. |
| `--log-file <path>` | Also write every log event to a file as JSON lines. |

Exit codes: `0` success, `1` pipeline failed, `2` usage or parse error, `130` cancelled.

## Logging

Logging uses [Serilog](https://serilog.net). Every job and step is logged with its status, exit code and duration,
and the run ends with a summary of all jobs and steps. Each message carries `JobId`, `StepName` and `StepIndex`
(and `ExitCode` for failures), so a log file can be filtered per step.

- Console: one readable line per event, prefixed with the job and step.
- `--log-file run.jsonl`: JSON lines with the structured properties, for searching or aggregating runs.
- Script output lines are logged as `IsOutput` events.
- Step scripts are not logged, because they may contain substituted secrets.

Core has no dependency on a specific sink: `SerilogRunLogger` wraps any `ILogger`, and `IRunLogger` can be implemented for other logging systems.

## Architecture

All functionality lives in `TNagy.PipelineRunner.Core`. The CLI project only parses arguments and prints output.

```
Pipeline file ──► IPipelineProvider ──► PipelineDefinition (provider-neutral model)
                                              │
                                              ▼
                 PipelineEngine ── JobOrdering, ConditionEvaluator, ExpressionResolver
                        │
            ┌───────────┴────────────┐
            ▼                        ▼
     IStepHandler (steps)   IExecutionBackend ──► IJobSession (per job)
     Script, Checkout,       Local (host shell)
     plus provider/plugin    Docker (container, docker exec per step)
```

| Area | Namespace / folder | Contents |
| --- | --- | --- |
| Model | `Model/` | `PipelineDefinition`, `JobDefinition`, `StepDefinition` |
| Providers | `Providers/` | `IPipelineProvider`; `GitHubActions/`, `AzureDevOps/` built-ins; `Yaml/` helpers |
| Expressions | `Expressions/` | `${{ }}` and `$(VAR)` resolution; `if` / `condition` evaluation |
| Steps | `Steps/` | `IStepHandler`; script and checkout handlers |
| Execution | `Execution/` | `IExecutionBackend`, `IJobSession`; local and Docker backends |
| Engine | `Engine/` | `PipelineEngine`, `JobOrdering`, run results |
| Catalog | `Catalog/` | `RunnerCatalog`: registry of providers, handlers and backends; plugin loading |

### Supported pipeline features

- **Jobs:** GitHub `needs` and Azure `dependsOn` (job and stage level). Jobs run in dependency order, one at a time.
- **Conditions:** `success()`, `failure()`, `always()`, `cancelled()`, literal `true`/`false`, and `==` / `!=` comparisons. Jobs without a condition run only when their dependencies succeeded.
- **Steps:** `run` (GitHub), `script` / `bash` / `pwsh` / `powershell` and inline `Bash@3` / `PowerShell@2` tasks (Azure), `continue-on-error`, `continueOnError`, `working-directory`, `workingDirectory`, step `env`.
- **Variables:** workflow `env`, Azure `variables` (map or list form), job-level variables, `--var`, predefined values such as `Build.SourcesDirectory`. Names with dots also get shell-friendly aliases, e.g. `BUILD_SOURCESDIRECTORY`.
- **Expressions:** `${{ env.X }}`, `${{ vars.X }}`, `${{ secrets.X }}`, `${{ github.workspace }}`, `${{ runner.os }}`; `$(X)` macros for Azure.
- **Checkout:** `actions/checkout` and Azure `checkout:` are acknowledged. The workspace is already local.

### Known limitations

- Matrix strategies, services, reusable workflows, templates, variable groups, and Azure resources are not expanded. Each is reported as a warning. A matrix job runs once.
- Actions and tasks other than checkout and inline script tasks are skipped with a warning, unless a plugin provides a handler for them.
- Conditions beyond the forms listed above fall back to `success()` with a warning.
- Secrets are only available through `--secret`. The runner does not read them from the environment.
- Docker needs a running daemon and the `docker` client on `PATH`. The Docker backend calls the docker CLI and does not use the Docker API.
- The local backend runs on the host, so scripts use the host's tools and OS. Its environment is Linux-oriented (`bash` by default).

### Jenkins

Declarative Jenkinsfiles (`pipeline { ... }`) run through the same engine. Stages run one after another.
Supported: `environment`, string and text `parameters` (their defaults), `agent { docker { image } }`,
`sh` (including `sh(script: ...)` and `'''` blocks), `echo`, and `dir`.
Scripted pipelines (`node { }`), `when`, `post`, `parallel`, `bat`, and credentials are not supported; they are
reported as warnings or rejected with an error. Groovy interpolation such as `${env.X}` is passed to the shell unchanged.

## Extending the runner

Everything an extension needs is in `TNagy.PipelineRunner.Core`. Implement one or more of these interfaces:

| Interface | Use it to |
| --- | --- |
| `IPipelineProvider` | Support another CI/CD file format. Implement `CanParse`, `Parse` (returns a `PipelineDefinition`), and optionally `CreateStepHandlers`. |
| `IStepHandler` | Execute a kind of step, such as a custom action or task. `CanHandle` decides which steps it takes. |
| `IExecutionBackend` | Run jobs somewhere new, such as a remote runner or a VM. It returns an `IJobSession` that runs each script. |

Two ways to register an extension:

1. **In code:** `RunnerCatalog.CreateDefault().RegisterProvider(...)` (also `RegisterStepHandler`, `RegisterBackend`).
2. **As a plugin:** build a class library that contains public classes with a parameterless constructor, implementing any of the three interfaces. Copy the DLL into the `plugins` folder next to `TNagy.PipelineRunner`. Run `--list` to confirm it loaded.

`MSTest` tests in `tests/TNagy.PipelineRunner.Tests` show how to add a provider and a step handler (`ExtensibilityTests`).

## Examples

- `examples/github/.github/workflows/ci.yml`: two jobs with `needs` and `always()`.
- `examples/azure/azure-pipelines.yml`: two stages, macros, and an inline Bash task.
- `examples/jenkins/Jenkinsfile`: two stages with a `dir` block and a Docker agent.

## License

Released under the [MIT License](LICENSE).
