# InvoiceGuard

[![Build and test](https://github.com/Arren-VD/InvoiceGuard/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/Arren-VD/InvoiceGuard/actions/workflows/build.yml)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)
[![License: MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

Reads PDF and image invoices with two AI agents (extract, then verify), checks them against purchase orders and
policy in plain code, and either auto-approves them or escalates them with a drafted email to the vendor.

The full README (demo, architecture diagram, quick start) is coming next. Until then, see [`AGENTS.md`](AGENTS.md)
for the architecture and rules, and [`docs/decisions.md`](docs/decisions.md) for the design decisions.
