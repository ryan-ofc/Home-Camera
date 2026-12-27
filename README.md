# Home Camera

Aplicativo gratuito e de código aberto para ver suas câmeras de segurança no Windows e no Android, direto pela rede local, sem nuvem e sem conta.

*Free, open source Windows and Android app to watch your IP cameras (ONVIF/RTSP) over the local network. No cloud, no account. The interface is in Portuguese; contributions with translations are welcome.*

## O que ele faz

Os recursos abaixo são os do Windows. O app do Android faz quase tudo igual; as diferenças estão em [No Android](#no-android).

- Mostra todas as câmeras ao vivo em uma grade.
- Tira fotos do vídeo, salvas em `C:\Users\<você>\Home Camera`. Não ficam em Imagens porque a proteção contra ransomware do Windows pode impedir o app de gravar lá. A foto sai na hora, na qualidade do vídeo que está na tela: para mais detalhe, mude para a máxima antes.
- Grava vídeos em MP4 com o som da câmera (G.711 ou AAC), na mesma pasta das fotos e na qualidade que está na tela. Se a câmera cair, a gravação continua quando ela voltar. Uma hora ocupa perto de 0,5 GB na qualidade mínima e de 2 a 3 GB em HD.
- Toca o som da câmera ao vivo, pelo botão de alto-falante. Todas começam mudas.
- Fala pela câmera com o microfone do PC. Por enquanto, só nas câmeras dos aplicativos iCSee e XMEye. Se o login de voz for diferente do login do vídeo, o app pede na primeira vez.
- Vira as câmeras motorizadas, pelo botão de setas da barra que aparece ao passar o mouse sobre o vídeo. Elas giram devagar, para dar tempo de acertar a posição. Segure a seta do lado desejado para girar e solte para parar; sem soltar, dá para arrastar e mudar de lado. Só funciona por ONVIF, e algumas câmeras fixas anunciam esse recurso sem ter motor: nelas o botão aparece, mas nada acontece. O app já corrige as câmeras da Xiongmai, que giram ao contrário do padrão. Se outra câmera virar para o lado contrário, abra **Configurar** na engrenagem dela e inverta o eixo X (esquerda e direita) ou o Y (cima e baixo); vale só para aquela câmera.
- Troca a qualidade de cada vídeo. O botão fica na barra que aparece ao passar o mouse sobre ele. Todas começam na mínima, para pesar menos.
- Amplia uma câmera com duplo clique, na melhor resolução. `Esc` volta para a grade.
- Descobre o endereço do vídeo sozinho, por ONVIF. Para câmeras sem ONVIF, aceita uma URL RTSP.
- Lista todas as câmeras salvas no painel **Dispositivos**, com pesquisa por nome ou IP. Dois cliques em uma câmera a habilitam ou desabilitam no layout. A engrenagem de cada uma permite reiniciar o aparelho, habilitar ou desabilitar no layout, remover e configurar.
- Localiza as câmeras da rede e, quando o roteador muda o IP de uma câmera salva, corrige sozinho.
- Reconecta sozinho quando a câmera cai ou a imagem para.
- Guarda as senhas no Gerenciador de Credenciais do Windows, nunca em arquivo.

## Instalar

### Windows

Baixe o arquivo `HomeCamera-<versão>-x64.msi` e abra. Funciona no Windows 10 e 11 de 64 bits e já traz tudo o que o app precisa, inclusive o .NET. O Windows pede permissão de administrador e, como o instalador ainda não tem assinatura digital, pode mostrar um aviso de aplicativo desconhecido.

Uma versão nova substitui a antiga e mantém as câmeras. Ao desinstalar, a lista de câmeras, as senhas, as fotos e os vídeos ficam no computador. Para apagar também as senhas, remova as câmeras no app antes de desinstalar.

As edições N do Windows precisam do Media Feature Pack, gratuito, da Microsoft, para gravar vídeos e abrir som em AAC.

### Android

Precisa do Android 8 ou mais novo, em um celular de 64 bits. Ainda não há um APK publicado: por enquanto é preciso [compilar](#compilar) o app e copiar o APK para o celular. Ao abrir o arquivo, o Android pede para liberar a instalação de apps dessa origem.

## Como usar

1. No painel **Dispositivos**, clique em **Localizar**. O app procura as câmeras ligadas na sua rede.
2. Clique em **Adicionar** na câmera achada e informe o nome, o usuário e a senha dela.
3. Clique em **Testar conexão** e depois em **Salvar**.

Se a câmera não aparecer, use **Adicionar câmera** e informe o IP e a porta ONVIF.

A porta ONVIF costuma ser `8899` (câmeras dos apps XMEye e iCSee), `80` ou `8000`. O usuário e a senha são os da própria câmera, que podem ser diferentes dos da conta no aplicativo do celular.

### No Android

O celular precisa estar no Wi-Fi da mesma rede das câmeras ou ligado a ela por uma VPN. O cadastro é separado do Windows: adicione as câmeras de novo, pelos mesmos passos.

- O painel mostra as câmeras na qualidade mínima, uma embaixo da outra ou, com o celular deitado, em duas colunas.
- Toque em uma câmera para abri-la na tela toda, na qualidade máxima. Lá ficam os botões de foto, gravação, ouvir, falar, qualidade e as setas. Toque no vídeo para esconder ou mostrar os botões.
- As fotos e os vídeos vão para a galeria, em `Pictures/Home Camera` e `Movies/Home Camera`.
- Em **Dispositivos**, toque em uma câmera para abrir, configurar, reiniciar, remover e escolher se ela aparece no painel.
- A gravação só continua com a câmera aberta na tela. Ao voltar para o painel ou sair do app, ela para e o que foi gravado fica salvo.

### Painel Dispositivos

Esta parte é do app do Windows.

| Sinal | Significado |
|---|---|
| Bolinha verde | Conectada e aparecendo no layout |
| Bolinha vermelha | Conectada, mas fora do layout |
| X vermelho | Salva, mas não conectada. Pare o mouse em cima para ver o motivo |

Uma câmera desabilitada não baixa vídeo: o app só confere a cada 15 segundos se ela responde.

**Reiniciar** manda a câmera reiniciar de verdade, pelo comando `SystemReboot` do ONVIF. Exige um usuário com permissão de administrador na câmera e não funciona nas cadastradas por URL RTSP.

### Localizar

A busca tem duas etapas: a pergunta padrão do ONVIF (WS-Discovery) a cada IP da rede e, para as câmeras que não respondem a ela, uma conferência das portas mais usadas. Ela nunca envia usuário nem senha, e só aceita redes locais de até 1024 IPs.

Enquanto uma câmera está conectada, o app guarda a identificação do aparelho. Se ela ficar 1 minuto sem responder, ele a procura e corrige o IP, desde que a identificação seja a mesma. Câmeras que não informam identificação precisam ser corrigidas em **Configurar**.

### Ver de fora de casa

Use uma VPN que leve a rede da casa até você, como o [Tailscale](https://tailscale.com) com uma rota de sub-rede (*subnet router*) em um computador que fique ligado. Conectado a ela, o Home Camera abre as câmeras pelos mesmos IPs, e o **Localizar** também funciona: em **Rede onde procurar**, use a rede da casa.

### Se não funcionar

| Mensagem | O que conferir |
|---|---|
| Sem resposta de IP:porta | O IP, a porta e se o PC está na mesma rede da câmera |
| A câmera recusou o usuário ou a senha | O login do dispositivo, no aplicativo do fabricante |
| A resposta não é ONVIF | A porta: tente `8899`, `80` ou `8000` |
| Não foi possível abrir o vídeo | Se o RTSP está ligado na câmera. No modo URL, também o caminho, o usuário e a senha |

No Windows, se aparecer um erro inesperado, os detalhes ficam em `%APPDATA%\HomeCamera\erros.txt`. O app tira as senhas dos endereços antes de gravar, mas confira o conteúdo antes de enviar a alguém: ele pode citar o IP da câmera.

## Compilar

### Windows

Precisa do Windows 10 ou 11 de 64 bits e do [SDK do .NET 10](https://dotnet.microsoft.com/download). No Visual Studio, use a versão 2026 e abra `HomeCamera.slnx`.

```bash
dotnet run --project src/HomeCamera.App
```

Testes:

```bash
dotnet test
```

Para testar com outra lista de câmeras, sem mexer na sua, defina `HOMECAMERA_FILE` com o caminho de um arquivo JSON.

Instalador, que fica em `installer/bin/Release/pt-BR`:

```bash
dotnet build installer -c Release
```

Ele é feito com o [WiX Toolset 5](https://wixtoolset.org), baixado sozinho na primeira vez. A versão do app e do instalador fica em `Directory.Build.props`; aumente-a a cada publicação, senão a versão nova não substitui a antiga.

### Android

Além do SDK do .NET 10, precisa do SDK do Android, do JDK 21 e dos componentes do .NET MAUI, que juntos ocupam alguns GB:

```bash
dotnet workload install maui-android
```

O projeto não faz parte do `HomeCamera.slnx`, para quem só quer o app do Windows não precisar instalar nada disso. Para gerar o APK:

```bash
dotnet build src/HomeCamera.Mobile -c Release
```

Ele fica em `src/HomeCamera.Mobile/bin/Release/net10.0-android`, no arquivo que termina em `-Signed.apk`. Se o SDK do Android ou o JDK não forem achados, informe as pastas com `-p:AndroidSdkDirectory=` e `-p:JavaSdkDirectory=`.

A assinatura é a de desenvolvimento, que muda de um computador para outro. O Android só atualiza um app com a mesma assinatura, então um APK compilado em outro computador exige desinstalar o anterior, o que apaga as câmeras cadastradas no celular.

A versão fica em `HomeCamera.Mobile.csproj`; aumente também o `ApplicationVersion`.

## Estrutura

| Pasta | Conteúdo |
|---|---|
| `src/HomeCamera.Core` | Cadastro, senhas, ONVIF, busca na rede, RTSP e som. Usado pelos dois apps, não depende da interface |
| `src/HomeCamera.App` | App do Windows: interface WPF e leitura do vídeo |
| `src/HomeCamera.Mobile` | App do Android, em .NET MAUI |
| `tests/HomeCamera.Tests` | Testes do Core |
| `installer` | Instalador MSI |

## Segurança

- No Windows, a lista de câmeras fica em `%APPDATA%\HomeCamera\cameras.json`, sem senhas. No Android, ela fica na área privada do app, e as senhas ficam separadas, criptografadas com uma chave do próprio aparelho. Nada disso entra no backup do Android.
- O vídeo e o ONVIF passam pela rede local sem criptografia, que é como a maioria dessas câmeras funciona. Não abra as portas da câmera para a internet; para ver de fora, use uma VPN.
- Ao falar pela câmera, a senha vai pela rede com uma proteção fraca, a única que o protocolo dessas câmeras aceita.
- Troque a senha de fábrica das câmeras.

## Licença

Copyright (C) 2026 ryan-ofc. Distribuído sob a [GNU GPL 3.0](LICENSE), sem garantia: você pode usar, modificar e redistribuir, e quem distribuir uma versão modificada precisa oferecer o código dela sob a mesma licença.

No Windows, o vídeo é lido com [OpenCvSharp](https://github.com/shimat/opencvsharp) e [OpenCV](https://opencv.org) (Apache 2.0), que incluem o [FFmpeg](https://ffmpeg.org) (LGPL 2.1). No Android, com o [LibVLC](https://www.videolan.org/vlc/libvlc.html) e o LibVLCSharp (LGPL 2.1), em um app feito com [.NET MAUI](https://github.com/dotnet/maui) (MIT). Os ícones são do [Feather](https://feathericons.com) (MIT). A lista completa do app do Windows, com as licenças, está em [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
