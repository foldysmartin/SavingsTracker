FROM mcr.microsoft.com/devcontainers/dotnet:10.0

ARG PLANTUML_VERSION=1.2024.8

RUN apt-get update \
 && apt-get install -y --no-install-recommends openjdk-17-jre-headless curl ca-certificates \
      libfreetype6 libharfbuzz0b libfontconfig1 fonts-dejavu-core \
 && mkdir -p /opt/plantuml \
 && curl -fsSL -o /opt/plantuml/plantuml.jar \
      "https://github.com/plantuml/plantuml/releases/download/v${PLANTUML_VERSION}/plantuml-${PLANTUML_VERSION}.jar" \
 && printf '#!/bin/sh\nexec java -jar /opt/plantuml/plantuml.jar "$@"\n' > /usr/local/bin/plantuml \
 && chmod +x /usr/local/bin/plantuml \
 && apt-get clean \
 && rm -rf /var/lib/apt/lists/*
