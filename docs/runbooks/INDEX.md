# runbooks/INDEX.md

| File | Purpose | Cadence |
|------|---------|---------|
| [opensearch-aws-validation.md](opensearch-aws-validation.md) | Manual / scheduled validation of AWS-specific behaviors (SigV4, endpoint loud-fail, ISM capability detection, credential rotation) for the OpenSearch provider. | Pre-release; nightly when AWS credentials available. |
| [updating-dependencies.md](updating-dependencies.md) | Update the NuGet packages: keep the AWS packages on one `AWSSDK.Core`, the pins for older frameworks, and the vulnerability check. | Before each release; when reviewing a Dependabot pull request |
