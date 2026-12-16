# CareConnect: availability, health checks and load testing

This page says plainly what CareConnect does today for uptime, and what it does not yet do.

## What is in place

| Item | What it gives you |
|------|-------------------|
| `GET /health/live` | Answers "Healthy" while the process is running. Use it for restart decisions. |
| `GET /health/ready` | Answers "Healthy" only when the database answers within 5 seconds. Use it for load balancers. |
| Safe job claim | If two CareConnect servers share one database, a scheduled Message Job runs on exactly one of them. |
| Shared key ring (optional) | `DataProtection:KeyPath` and `DataProtection:ApplicationName` let two servers read the same saved passwords. |
| Retry, dead-letter queue, duplicate guard | A message that fails is retried, and a repeat of the same message id is refused. |
| `scripts/Load-Test-Mllp.ps1` | Measures how many messages per second a channel accepts, and how fast. |

Both health endpoints are anonymous (a load balancer cannot sign in) and return only the word Healthy or Unhealthy, never details.
Outside development the site redirects http to https, so have the load balancer probe over https, or end TLS at the load balancer.

## Supported layout today: active / passive

```
 EHR / senders ─► TCP + HTTPS load balancer ─► Node A (active)    ┐
                  (probe /health/ready)    └─► Node B (standby)   ├─► one SQL Server (Always On or a failover cluster)
```

1. Run the same build on two servers, both pointing at the same SQL Server database.
2. Put the load balancer in front. It sends traffic to the node whose `/health/ready` is Healthy. For MLLP, use a TCP load balancer on the channel port.
3. Keep **one** node taking traffic at a time (priority or failover mode in the load balancer).
4. Make the SQL Server itself highly available (Always On availability group or a failover cluster). CareConnect has one database, so that database is the single point of failure unless you do this.
5. For saved passwords to work on both nodes, set the same `DataProtection:KeyPath` (a shared folder) and `DataProtection:ApplicationName` on both, **before** saving any passwords. On an existing install, set them and then re-enter the saved passwords once.

## Not supported yet (be honest with buyers)

- **Active / active.** The folder watcher, SFTP, HTTP polling and retry workers run on every node. With two active nodes the same file or retry could be handled twice. Only the scheduled Message Jobs are protected today.
- **Run now** on a job uses a per-server lock, so two people on two nodes could start the same job at the same moment.
- **Automatic failover of an in-flight message.** A message being processed when a node dies is picked up by the retry worker only after the node (or the standby) is back and the message shows as failed or pending.
- **Capacity numbers.** There is no published figure for messages per second. Measure your own with the load test below on your own hardware, and keep the result.

## Load test

Use a test channel. Every message creates a real log row.

```powershell
.\scripts\Load-Test-Mllp.ps1 -Port 2575 -Messages 2000 -Connections 10
.\scripts\Load-Test-Mllp.ps1 -Port 2575 -Messages 5000 -Connections 25 -MaxP95Ms 500
```

It prints messages per second, the share acknowledged with AA, and the latency (average, p50, p95, p99, max). It exits with an error when fewer than 99.9 % are acknowledged, or when the p95 latency is above `-MaxP95Ms`, so it can run in a build pipeline.

A sensible routine: run it at 1, 10 and 25 connections, write the three results down, and look at Monitoring afterwards (Delivered count equals Acknowledged, error rate 0).

## Automated tests

```powershell
dotnet test CareConnect.Tests
```

These check the logic that does not need a database or a network: job parsing and typing, schedule maths, patient-data masking, blocked-address and folder rules, and the sample-to-fields drafter.
