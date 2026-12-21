# Docker para OpenWigiDash

Widgets de toque para acompanhar e controlar o Docker pelo painel do OpenWigiDash, pensados para dev, devops e infra.
Tudo é visual e por toque: nada de digitar. Ações que derrubam algo (parar, reiniciar, derrubar o Compose, limpar
disco, reiniciar o Docker) pedem **toque longo**; um toque simples só avisa "Segure para ...".

## Widgets

| Widget | Tamanhos | O que mostra | Toque | Toque longo |
| --- | --- | --- | --- | --- |
| Containers | Small, Wide, Large | Rodando, com problema e parados, com a lista | Abre a tela cheia de containers | — |
| Container (atalho) | Mini, Small | Um container escolhido: estado, CPU e memória | Logs (ou inicia, se parado) | Para ou inicia |
| Alerta | Small, Wide | Container unhealthy, reiniciando ou que saiu com erro | Passa para o próximo problema | — |
| Quem mais consome | Small, Wide, Large | Os containers que mais gastam CPU ou memória | Alterna CPU e memória | — |
| Uso do host | Wide | CPU e memória do Docker, com histórico | — | — |
| Engine | Mini, Small | Versão, contexto e se o Docker está de pé | Abre o Docker Desktop se estiver parado | Reinicia o Docker Desktop |
| Hosts | Mini, Small, Wide | Contextos remotos (SSH e TLS): online e containers | Troca o host que os widgets mostram | — |
| Rede | Mini, Small | Entrada e saída de rede dos containers | — | — |
| Disco | Small, Wide | Imagens, volumes, cache de build e o que dá para liberar | — | Limpa imagens soltas e cache |
| Último build | Small, Wide | A imagem mais recente: tag, tamanho e camadas | — | — |
| Logs ao vivo | Wide, Large | O log de um container, com erros em destaque | Abre a tela cheia de logs | — |
| Compose | Small, Wide, Large | Um projeto do Compose e seus serviços | Abre a tela cheia do projeto | Large: reiniciar e derrubar |

Telas cheias: **Containers** (filtros, grade 3x4, parar/iniciar/reiniciar/logs em cada card), **Logs** (troca de
container, filtros de erro e aviso, pausar, deslizar para ver linhas antigas) e **Compose** (subir tudo, reiniciar,
derrubar). Deslizar para baixo fecha.

## Como conecta

O plugin fala direto com a API do Docker Engine, sem chave nem conta:

- **Local (Windows):** pelo named pipe do Docker Desktop (`npipe:////./pipe/docker_engine`).
- **Remotos:** pelos contextos do Docker (`docker context create ...`). SSH usa `docker system dial-stdio` no host
  remoto (precisa de chave SSH sem senha ou de um agente); TCP usa os certificados TLS do contexto.

Na página do plugin, no Manager, dá para seguir o contexto atual do Docker ou fixar um. O Compose usa o `docker
compose` da máquina (com as labels `com.docker.compose.*`) e cai para a API quando o CLI não existe.

## Desenvolvimento

```powershell
dotnet test tests/DockerWidget.Tests
.\deploy.ps1 -Configuration Release            # com o Manager fechado
.\deploy.ps1 -Configuration Release -RestartManager
```

Os testes de desenho e toque usam System.Drawing e só rodam no Windows (no CI rodam todos).

## Licença

MIT.
