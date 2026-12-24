# Kubernetes example

Nexus and its PostgreSQL on Kubernetes, with Kustomize. It is meant for a small
cluster such as k3s on one server, and needs a [Meety](https://github.com/russlank/meety)
that runs already, in the same cluster or elsewhere. With Docker Compose the installation
is simpler: [Deployment](../../doc/deployment.md).

- [What you get](#what-you-get)
- [What the cluster needs](#what-the-cluster-needs)
- [Install](#install)
- [Nexus Admin and the internet](#nexus-admin-and-the-internet)
- [Meety in the same cluster](#meety-in-the-same-cluster)
- [A PostgreSQL of your own](#a-postgresql-of-your-own)
- [Back up and restore](#back-up-and-restore)
- [Update](#update)
- [Problems](#problems)

## What you get

```mermaid
flowchart LR
    U[Users] -- "nexus.your-domain.org" --> I
    A[Administrators] -- "nexus-admin.your-domain.org" --> I
    subgraph Cluster
        I[Ingress controller<br>HTTPS] -- "8090" --> N[Nexus]
        I -- "8091" --> N
        N --> D[("PostgreSQL<br>volume")]
        N --> F[("Files<br>volume")]
    end
    N -- "asks for a meeting" --> M[Meety]
```

| File | Content |
|---|---|
| [base/](base) | Nexus, PostgreSQL, the address for users, rules for the network |
| [overlays/example/](overlays/example) | One installation: copy this folder and edit it |
| [overlays/example/nexus-admin.yaml](overlays/example/nexus-admin.yaml) | The address of Nexus Admin. **Read [the risk](#nexus-admin-and-the-internet) first** |
| [verify.sh](verify.sh) | Checks an installation from outside |

- **Nexus runs once.** A second server on the same database stops with exit code 4, so an update takes it away for some seconds.
- **Everything is in the volume of PostgreSQL**, except the files in messages: they are in the claim `meety-nexus-files`.
- Both run without root and with a read-only file system, and fit the profile `restricted` of Pod Security.
- Only the ingress controller reaches Nexus, and only Nexus reaches the database.

## What the cluster needs

| | Why |
|---|---|
| An ingress controller. The example is for Traefik, as in k3s | HTTPS, and the event stream |
| cert-manager with a ClusterIssuer, here `letsencrypt`, or certificates of your own | Browsers need HTTPS |
| A default StorageClass | The volume of PostgreSQL, 2 GB, and the one for files, 10 GB |
| A network that enforces NetworkPolicy (k3s does) | Otherwise every pod can reach Nexus and the database |
| The controller sees the real addresses of the callers: `externalTrafficPolicy: Local` at its Service | Nexus limits attempts to sign in for each address. Otherwise all people share one limit, and the filter for Nexus Admin does not work |
| Two names in the DNS that lead to the cluster | Nexus and Nexus Admin |

For the Traefik of k3s, the last but one is this setting of the cluster:

```yaml
# kubectl apply -f
apiVersion: helm.cattle.io/v1
kind: HelmChartConfig
metadata:
  name: traefik
  namespace: kube-system
spec:
  valuesContent: |-
    service:
      spec:
        externalTrafficPolicy: Local
```

If Traefik has such a HelmChartConfig already, add the lines there: there can be only one.

## Install

```bash
git clone https://github.com/russlank/meety-nexus.git
cd meety-nexus/deploy/kubernetes/overlays
cp -r example my-nexus && cd my-nexus
cp secrets.properties.example secrets.properties
```

1. `config.properties`: your names, the address of Meety, and the network of the pods. The names of the Ingresses
   come from here.
2. `secrets.properties`: a password for the database, and a key of
   [Meety's integration API](https://github.com/russlank/meety/blob/main/doc/integration-api.md). Git ignores this file.
3. `kustomization.yaml`: the version, the ingress controller and its namespace, and the issuer of the certificates.
4. `nexus-admin.yaml`: [decide who may open Nexus Admin](#nexus-admin-and-the-internet).

```bash
kubectl kustomize . | less       # what will be there
kubectl apply -k .
kubectl -n meety-nexus rollout status deploy/meety-nexus
../../verify.sh nexus.your-domain.org nexus-admin.your-domain.org
```

Then the first administrator. The link works once, for 30 minutes:

```bash
nexus() { kubectl -n meety-nexus exec deploy/meety-nexus -- dotnet Meety.Nexus.Server.dll "$@"; }
nexus status                     # Meety must answer
nexus admin create anna
```

All other [commands](../../doc/operations.md#commands) work in the same way. Whoever may run
`kubectl exec` in this namespace can do everything, without a password.

At last, create two users, sign in with two browsers, and make a call.

## Nexus Admin and the internet

As it is, the example opens Nexus Admin to the internet. That is convenient, and it is **a risk**:

- Only a name and a password protect it. There is no second factor.
- Whoever gets in can sign in as any user, see who calls whom, and delete everybody.
- A hole in the sign-in would be open to everybody, until you update.
- The name is public: certificates appear in public lists, and then strangers try.

[What Nexus does against it](../../doc/security.md#nexus-admin-on-the-internet), and what you have to do. There are three ways:

| | How | Safety |
|---|---|---|
| **No address** | Remove the line `nexus-admin.yaml` in `kustomization.yaml` | Best |
| **Only for your networks** | Take away the `# ` before the annotation and before the last part of `nexus-admin.yaml`, and name your networks there | Good |
| **For everybody** | As it is | Only with long passwords, names that nobody guesses, and updates at once |

**No address.** Set `Nexus__Admin__PublicBaseUrl=http://127.0.0.1:8091` in `config.properties`. If the address existed
before, delete it, because `kubectl apply` does not:

```bash
kubectl -n meety-nexus delete ingress/meety-nexus-admin networkpolicy/meety-nexus-admin
```

To use Nexus Admin, keep this running and open `http://127.0.0.1:8091` in Chrome, Edge or Firefox:

```bash
kubectl -n meety-nexus port-forward svc/meety-nexus 8091:8091
```

**Only for your networks.** Try it from outside, for example with a phone without Wi-Fi: the answer must be `403`.

- If everybody gets `403`, Traefik does not see the real addresses: `externalTrafficPolicy: Local` is missing.
  Do not add the network of the pods to the list. That would let everybody in.
- With another namespace, change the name in the annotation: `<namespace>-nexus-admin-networks@kubernetescrd`.
- The Ingress NGINX Controller has the annotation `nginx.ingress.kubernetes.io/whitelist-source-range` for this. Leave out
  the Middleware.

## Meety in the same cluster

Nexus 0.5 needs Meety 0.5, with Nexus as one of its integrations. In Meety's configuration, with the addresses of
your installation:

```properties
Meety__Integrations__0__Id=nexus
Meety__Integrations__0__Keys__0=<meety-api-key of secrets.properties>
# Back to Nexus after a meeting; without it Meety's page closes, and Nexus writes a warning.
Meety__Integrations__0__ReturnOrigins__0=https://nexus.example.com
# Optional: calls end sooner. Needs LiveKit's webhooks in Meety (Meety__Observability__LiveKitWebhooks=true).
Meety__Integrations__0__NotificationUrl=https://nexus.example.com/integration/meety/v1/notifications
Meety__Integrations__0__NotificationSecret=<meety-notification-secret of secrets.properties>
Meety__Integrations__0__NotificationKeyId=1
```

The notifications go through Nexus's public address: its pods let only the ingress controller in.

Planned meetings need a signing secret in Meety (`Meety__Scheduling__SigningSecret` there); without it, users get
meetings for now only.

Nexus can use the public address of Meety. The way inside is shorter: in `config.properties`,

```properties
Nexus__Meety__ApiUrl=http://meety.meety:8080
```

Meety's example lets only the ingress controller in. This rule, in the namespace of Meety, adds Nexus:

```yaml
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata:
  name: meety-from-nexus
  namespace: meety
spec:
  podSelector:
    matchLabels:
      app.kubernetes.io/name: meety
  policyTypes: [Ingress]
  ingress:
    - from:
        - namespaceSelector:
            matchLabels:
              kubernetes.io/metadata.name: meety-nexus
          podSelector:
            matchLabels:
              app.kubernetes.io/name: meety-nexus
      ports:
        - port: 8080
```

## A PostgreSQL of your own

Version 18. Put `database-connection=Host=…;Database=nexus;Username=nexus;Password=…;SSL Mode=VerifyFull` into
`secrets.properties`, and add this to `patches` in `kustomization.yaml`:

```yaml
  - patch: |-
      apiVersion: apps/v1
      kind: Deployment
      metadata:
        name: meety-nexus
      spec:
        template:
          spec:
            containers:
              - name: nexus
                env:
                  - name: Nexus__Database__ConnectionString
                    value: null
                    valueFrom:
                      secretKeyRef: { name: meety-nexus-secrets, key: database-connection }
  - target: { name: meety-nexus-database }
    patch: |-
      $patch: delete
      kind: any
      metadata:
        name: any
```

`database-password` stays in the file and is not used. More about it:
[Deployment](../../doc/deployment.md#a-postgresql-of-your-own).

## Back up and restore

Save the database and your folder with `secrets.properties`. Both contain secrets, and the database everybody's names:

```bash
kubectl -n meety-nexus exec meety-nexus-database-0 -- pg_dump -U nexus -Fc nexus > nexus.dump
```

Restore it into a new database, and then exchange the two:

```bash
db() { kubectl -n meety-nexus exec -i meety-nexus-database-0 -- "$@"; }
db createdb -U nexus nexus_restored
db pg_restore -U nexus -d nexus_restored --exit-on-error < nexus.dump
kubectl -n meety-nexus scale deploy/meety-nexus --replicas 0
kubectl -n meety-nexus wait --for=delete pod -l app.kubernetes.io/name=meety-nexus
db psql -U nexus -d postgres -c 'ALTER DATABASE nexus RENAME TO nexus_before_restore' \
  -c 'ALTER DATABASE nexus_restored RENAME TO nexus'
kubectl -n meety-nexus scale deploy/meety-nexus --replicas 1
kubectl -n meety-nexus rollout status deploy/meety-nexus
nexus cleanup --yes              # the function from "Install"
```

**Files:** the image has no shell and no `tar`, so back up the claim `meety-nexus-files` with the tools of the cluster,
for example snapshots of the StorageClass, after the database. Restore it with Nexus scaled to 0, together with the
database of the same time; a database without its files shows them as lost.

What to think of afterwards: [Operations](../../doc/operations.md#restore).

## Update

1. Read the [changelog](../../CHANGELOG.md), and back up. An older version refuses newer tables.
2. Set the new `newTag` in `kustomization.yaml`, and compare the files with the new example.
3. `kubectl apply -k .`, then `verify.sh`.

**Remove it:** `kubectl delete -k .` deletes the namespace with the volume, so **all users and the history too**.

## Problems

```bash
kubectl -n meety-nexus get pods,ingress,certificate
kubectl -n meety-nexus logs deploy/meety-nexus
```

| What you see | Why, and what to do |
|---|---|
| `meety-nexus` starts again and again | The log has the reason, the [exit code](../../doc/operations.md#exit-codes) the kind |
| "Waiting for the database" | PostgreSQL does not run yet, or has no volume: `kubectl -n meety-nexus describe pod meety-nexus-database-0` |
| "password authentication failed" | `database-password` was changed after the first start. [Change it in PostgreSQL](../../doc/operations.md#change-the-password-of-the-database) |
| `nexus status`: Meety does not answer | [Meety in the same cluster](#meety-in-the-same-cluster), or the pods cannot use the public address |
| "Too many attempts" for everybody | `Nexus__Proxy__TrustedNetworks__0` is not the network of the pods, or `externalTrafficPolicy` is not `Local` |
| Nexus Admin: the sign-in does not stay | Open exactly the address in `Nexus__Admin__PublicBaseUrl` |
| Nothing over `http://` | Intended: the example answers only HTTPS. Traefik can [lead from HTTP to HTTPS](https://doc.traefik.io/traefik/reference/install-configuration/entrypoints/) for the whole cluster |
