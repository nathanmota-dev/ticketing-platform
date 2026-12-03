#!/usr/bin/env bash
# Checks the edge Terraform without installing Terraform or having a Cloudflare account: fmt, init, validate and
# test (mocked provider) in the official image. The module goes in through stdin (tar), so it works where Docker
# can't mount the project folder.
#
#   infra/terraform/edge/check.sh          # fmt -check, validate, test
#   infra/terraform/edge/check.sh lock     # refreshes .terraform.lock.hcl (after changing the provider version)

set -euo pipefail

TERRAFORM_IMAGE="${TERRAFORM_IMAGE:-hashicorp/terraform:1.17.3}"
cd "$(dirname "${BASH_SOURCE[0]}")"

files=(*.tf tests/*.tftest.hcl)
[[ -f .terraform.lock.hcl ]] && files+=(.terraform.lock.hcl)

if [[ "${1:-}" == "lock" ]]; then
    tar -c "${files[@]}" | docker run -i --rm --entrypoint sh "$TERRAFORM_IMAGE" -c '
        mkdir /w && cd /w && tar -x &&
        terraform init -backend=false -input=false -upgrade >&2 &&
        terraform providers lock -platform=linux_amd64 -platform=linux_arm64 -platform=darwin_amd64 -platform=darwin_arm64 -platform=windows_amd64 >&2 &&
        cat .terraform.lock.hcl' >.terraform.lock.hcl.new
    mv .terraform.lock.hcl.new .terraform.lock.hcl
    echo "Updated .terraform.lock.hcl"
    exit 0
fi

tar -c "${files[@]}" | docker run -i --rm --entrypoint sh "$TERRAFORM_IMAGE" -c '
    set -e
    mkdir /w && cd /w && tar -x
    echo "== terraform fmt -check";  terraform fmt -check -recursive -diff
    echo "== terraform init";        terraform init -backend=false -input=false -lockfile=readonly >/dev/null
    echo "== terraform validate";    terraform validate
    echo "== terraform test";        terraform test'
