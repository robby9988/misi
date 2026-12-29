# Short names for the repository build and clean commands. The package.json
# scripts they call stay the source of truth; docs/development.md documents both.
.DEFAULT_GOAL := help
.PHONY: help build clean

PNPM ?= pnpm

help:
	@echo "make build        pnpm run build           complete repository build"
	@echo "make clean        pnpm run clean           remove build outputs and safe deleted-package residue"

build:
	$(PNPM) run build

clean:
	$(PNPM) run clean
