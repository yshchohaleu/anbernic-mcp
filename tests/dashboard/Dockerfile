# The MustardOS 2606.0 Web Dashboard server, built from source (GPL-3.0, fetched at build time),
# with stand-ins for the handheld scripts it calls.
FROM debian:bookworm-slim AS build
RUN apt-get update && apt-get install -y --no-install-recommends gcc libc6-dev git ca-certificates
RUN git clone --depth 1 --branch 2606.0_Andromeda https://github.com/MustardOS/frontend /src
WORKDIR /src
RUN gcc -O2 -D_GNU_SOURCE -DMINIZ_NO_ZLIB_COMPATIBLE_NAMES -I. -I./vendor -o /muweb \
    module/muweb.c common/base/image_ext.c common/base/totp.c common/content/lookup.c \
    common/content/core/state_preview.c common/storage/mount.c vendor/miniz/miniz.c -lpthread -lm

FROM debian:bookworm-slim
COPY --from=build /muweb /muweb
COPY entrypoint.sh status.sh screen.sh /opt/fake/
COPY seed/ /opt/seed/
RUN chmod +x /opt/fake/*.sh && cp -a /opt/seed/opt/. /opt/ && cp -a /opt/seed/mnt/. /mnt/
ENTRYPOINT ["/opt/fake/entrypoint.sh"]
