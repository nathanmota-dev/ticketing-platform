# The local edge's nginx with its config baked in (a build, not a bind mount, so it works where Docker can't mount
# the project folder). After changing nginx.conf.template: docker compose --profile edge up -d --build nginx
FROM nginx:1.28-alpine

# The image's entrypoint renders the template into /etc/nginx/nginx.conf at start. Only EDGE_* variables are replaced,
# so nginx's own variables ($host, $remote_addr...) stay as they are.
ENV NGINX_ENVSUBST_OUTPUT_DIR=/etc/nginx \
    NGINX_ENVSUBST_FILTER=^EDGE_ \
    EDGE_RATE_LIMIT=30r/s \
    EDGE_RATE_LIMIT_BURST=60
COPY nginx.conf.template /etc/nginx/templates/nginx.conf.template
