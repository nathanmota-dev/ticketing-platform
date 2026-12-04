# k6 with the load test scripts baked in (a build, not a bind mount, as Docker Desktop can't always mount the project
# folder). It runs inside the Compose network and reaches the edge at https://nginx. Run through infra/load/run.sh.
FROM grafana/k6:2.4.0
COPY k6/ /load/k6/
USER root
RUN mkdir /results && chown k6 /results
USER k6
