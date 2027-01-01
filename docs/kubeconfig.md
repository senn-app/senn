# A kubeconfig that can only read

To look into a cluster, Senn needs a kubeconfig. The one that came with your cluster can usually do everything: on k3s that is `/etc/rancher/k3s/k3s.yaml`. Senn only reads with whatever you give it. But a file that can only read is better to have lying around.

These commands make an account in the cluster that can list what Senn asks for and nothing else, and a kubeconfig for it. They use `sudo`, because on k3s only root can manage the cluster. If you are root already, or if your own account manages the cluster, leave `sudo` out.

If you run Senn as root or with `sudo`, do the steps of this page in a login as root. `sudo -i` gives you one, and `exit` ends it. As root, Senn uses only what is root's and nobody else can change: the file you named, and every folder above it.

## 1. Make the account

```
sudo kubectl apply -f - <<'EOF'
apiVersion: v1
kind: Namespace
metadata:
  name: senn
---
apiVersion: v1
kind: ServiceAccount
metadata:
  name: senn
  namespace: senn
---
apiVersion: rbac.authorization.k8s.io/v1
kind: ClusterRole
metadata:
  name: senn-read-only
rules:
  - apiGroups: [""]
    resources: ["pods", "services", "persistentvolumeclaims"]
    verbs: ["list"]
  - apiGroups: ["networking.k8s.io"]
    resources: ["ingresses", "networkpolicies"]
    verbs: ["list"]
  - apiGroups: ["batch"]
    resources: ["cronjobs"]
    verbs: ["list"]
  - apiGroups: ["kustomize.toolkit.fluxcd.io"]
    resources: ["kustomizations"]
    verbs: ["list"]
  - apiGroups: ["helm.toolkit.fluxcd.io"]
    resources: ["helmreleases"]
    verbs: ["list"]
---
apiVersion: rbac.authorization.k8s.io/v1
kind: ClusterRoleBinding
metadata:
  name: senn-read-only
roleRef:
  apiGroup: rbac.authorization.k8s.io
  kind: ClusterRole
  name: senn-read-only
subjects:
  - kind: ServiceAccount
    name: senn
    namespace: senn
EOF
```

These are the eight kinds that [the probe `kube`](probes.md#kube) asks for. The last two belong to Flux. Without Flux they do no harm.

## 2. Write the kubeconfig

Run this as the user who runs Senn, also when that is root: `~` is the home folder of whoever types it. The file is then readable by that user only, also when an older one was open to others.

```
(
umask 077
f=~/.config/senn/read-only.kubeconfig
if [ -d "$f" ]; then
  echo "Nothing was written, because $f is a folder."
  exit 1
fi
[ -L "$f" ] || [ ! -e "$f" ] || chmod 600 "$f" || exit 1
server=$(sudo kubectl config view --raw --minify --flatten -o jsonpath='{.clusters[0].cluster.server}')
ca=$(sudo kubectl config view --raw --minify --flatten -o jsonpath='{.clusters[0].cluster.certificate-authority-data}')
token=$(sudo kubectl -n senn create token senn --duration=8760h)
if [ -z "$server" ] || [ -z "$token" ]; then
  echo "Nothing was written, because kubectl did not give us the address of the cluster or the token."
  exit 1
fi
mkdir -p ~/.config/senn && rm -f "$f.new" && echo "apiVersion: v1
kind: Config
clusters:
  - name: here
    cluster:
      server: $server
      certificate-authority-data: $ca
users:
  - name: senn
    user:
      token: $token
contexts:
  - name: senn
    context:
      cluster: here
      user: senn
current-context: senn" > "$f.new" && mv -f "$f.new" "$f" && echo "Written: $f" || rm -f "$f.new"
)
```

It ends with `Written:` and the path. If it does not, the reason stands above, and a file that was there before still has what it had.

The token is valid for a year, or less if your cluster allows less. When it has ended, the note says that the cluster did not accept the sign-in in this kubeconfig. Then run this step again. If it says "Nothing was written" because the account is gone, begin with step 1.

## 3. Try it

```
kubectl --kubeconfig ~/.config/senn/read-only.kubeconfig auth can-i list pods -A
kubectl --kubeconfig ~/.config/senn/read-only.kubeconfig auth can-i list secrets -A
kubectl --kubeconfig ~/.config/senn/read-only.kubeconfig auth can-i delete pods -A
```

The answers should be `yes`, `no` and `no`. Then:

```
senn checkup --kubeconfig ~/.config/senn/read-only.kubeconfig
```

## Keep the file to yourself

It cannot change anything, and it cannot list the cluster's secrets. But it can read how every app is set up, also values that somebody wrote straight into an app's settings. Senn keeps none of these values. Somebody else who has the file could read them.

## Remove it

The third line deletes everything in the namespace `senn`. If you put anything else there, leave that line out and delete only the account: `sudo kubectl -n senn delete serviceaccount senn`.

```
sudo kubectl delete clusterrolebinding senn-read-only
sudo kubectl delete clusterrole senn-read-only
sudo kubectl delete namespace senn
rm ~/.config/senn/read-only.kubeconfig
```

With the namespace the account goes, and its token stops working. The three questions of step 3 leave a cache in `~/.kube/cache`, which holds no token.
