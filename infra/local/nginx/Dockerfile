# The local edge's nginx with its config baked in (a build, not a bind mount, so it works where Docker can't mount
# the project folder). After changing nginx.conf: docker compose --profile edge up -d --build nginx
FROM nginx:1.28-alpine
COPY nginx.conf /etc/nginx/nginx.conf
