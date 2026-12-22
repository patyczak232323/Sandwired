# Tests and builds on Gitea

Development happens on a private Gitea server; GitHub gets the official versions. Gitea runs only
the workflows in `.gitea/workflows`, GitHub only those in `.github/workflows`.

| Workflow | Starts | Does |
|---|---|---|
| `engine-tests.yml` | on every push that touches the engine | the same tests as on GitHub; benchmarks on `main` and manual runs |
| `unity-build.yml` | by hand: Actions, Unity build, Run workflow | Linux (IL2CPP), Windows (Mono), WebGL or Android; the build is an artifact of the run for 14 days |

## Secrets

Settings, Actions, Secrets of the repository on Gitea, the same names as on GitHub:

- every platform: `UNITY_LICENSE` (the whole `Unity_lic.ulf` file), `UNITY_EMAIL`, `UNITY_PASSWORD`
- Android also: `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASS`, `ANDROID_KEYALIAS_NAME`, `ANDROID_KEYALIAS_PASS`

Unity takes the account password only as a command line argument, which every user of the machine
can read. `unity/secret-args.c` is preloaded into Unity and fills the password in from a file, so
the process list shows only the name of that file.

## Runner

One `gitea-runner` service with the label `sandwired`. Every job runs in its own container, without
access to Docker. The images have to be on the machine:

```bash
docker build -t sandwired-ci:1 Tools/GiteaRunner/ci
docker pull unityci/editor:ubuntu-6000.0.46f1-linux-il2cpp-3   # also windows-mono-3, webgl-3, android-3
```

After changing `ci/Dockerfile`, build it under a new tag and change the tag in `engine-tests.yml`.

Unity's `Library` is kept between builds in the Docker volumes `sandwired-unity-<platform>`; delete
the volume if it ever gets corrupted.
