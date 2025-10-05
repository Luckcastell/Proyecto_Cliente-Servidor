using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

class Cliente
{
    const int PUERTO = 1234;
    const string PALABRA_ENVIO = "Cambio";
    const string PALABRA_FIN = "Fuera";

    static readonly object candadoConsola = new object();
    static void EscribirSeguro(string texto)
    {
        lock (candadoConsola) Console.WriteLine(texto);
    }

    // Para detectar mensajes completos recibidos (broadcasts)
    static readonly Regex RegexMensaje = new Regex(@"(?ms)(.+?)\r?\nCambio\r?\n", RegexOptions.Compiled);

    static void Main(string[] args)
    {
        // IP del servidor por argumento o prompt (Enter = 127.0.0.1)
        string ipServidor = args.Length > 0 ? args[0] : null;
        if (string.IsNullOrWhiteSpace(ipServidor))
        {
            Console.Write("IP del servidor (Enter = 127.0.0.1): ");
            ipServidor = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(ipServidor)) ipServidor = "127.0.0.1";
        }

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        string usuario = "";

        try
        {
            socket.Connect(IPAddress.Parse(ipServidor), PUERTO);
            EscribirSeguro($"[CLIENTE] Conectado a {ipServidor}:{PUERTO}");

            // —— Handshake de usuario con reintentos si está ocupado/invalidado ——
            while (true)
            {
                Console.Write("Nombre de usuario: ");
                var candidato = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(candidato)) continue;

                EnviarLinea(socket, "USER " + candidato.Trim());
                string? resp = LeerLinea(socket);
                if (resp == null)
                {
                    EscribirSeguro("[CLIENTE] Servidor cerró durante el handshake.");
                    return;
                }

                if (resp.Equals("OK", StringComparison.OrdinalIgnoreCase))
                {
                    usuario = candidato.Trim();
                    EscribirSeguro($"[CLIENTE] Usuario aceptado: {usuario}");
                    break;
                }
                else if (resp.Equals("TAKEN", StringComparison.OrdinalIgnoreCase))
                {
                    EscribirSeguro("[CLIENTE] Ese nombre ya está en uso. Probá con otro.");
                }
                else if (resp.Equals("INVALID", StringComparison.OrdinalIgnoreCase) ||
                         resp.Equals("EXPECT USER", StringComparison.OrdinalIgnoreCase))
                {
                    EscribirSeguro("[CLIENTE] Nombre inválido. Intentá de nuevo (1–25; letras/ñ/tildes, números, _ . -).");
                }
                else
                {
                    EscribirSeguro($"[CLIENTE] Respuesta inesperada del servidor: {resp}. Intentá de nuevo.");
                }
            }

            // —— Arranca el lector en segundo plano (ACK + broadcasts) ——
            IniciarLector(socket);

            EscribirSeguro("\nEscribí tu mensaje en varias líneas.");
            EscribirSeguro($"Para ENVIAR, escribí '{PALABRA_ENVIO}' en una línea sola.");
            EscribirSeguro($"Si el cuerpo termina con '{PALABRA_FIN}', se cierra la conexión.\n");

            var lineas = new List<string>();

            while (true)
            {
                Console.Write("> ");
                string? linea = Console.ReadLine();
                if (linea == null) break; // EOF

                if (string.Equals(linea, PALABRA_ENVIO, StringComparison.OrdinalIgnoreCase))
                {
                    string cuerpo = string.Join(Environment.NewLine, lineas);

                    string paquete =
                        $"---- {usuario} ----" + Environment.NewLine +
                        cuerpo + Environment.NewLine +
                        "-----------------" + Environment.NewLine +
                        PALABRA_ENVIO + Environment.NewLine;

                    byte[] bytes = Encoding.UTF8.GetBytes(paquete);
                    socket.Send(bytes);

                    // Ya no hacemos Receive bloqueante acá; el lector de fondo mostrará el ACK/broadcast

                    if (cuerpo.TrimEnd().EndsWith(PALABRA_FIN, StringComparison.OrdinalIgnoreCase))
                    {
                        EscribirSeguro("[CLIENTE] Fin solicitado (Fuera).");
                        break;
                    }

                    lineas.Clear();
                    continue;
                }

                lineas.Add(linea);
            }
        }
        catch (Exception ex)
        {
            EscribirSeguro($"[CLIENTE] Error: {ex.Message}");
        }
        finally
        {
            try { socket.Shutdown(SocketShutdown.Both); } catch { }
            try { socket.Close(); } catch { }
            EscribirSeguro("[CLIENTE] Conexión cerrada.");
        }
    }

    static void IniciarLector(Socket socket)
    {
        Task.Run(() =>
        {
            var acumulado = new StringBuilder();
            var buf = new byte[4096];

            try
            {
                while (true)
                {
                    int n = socket.Receive(buf);
                    if (n == 0) break;

                    string chunk = Encoding.UTF8.GetString(buf, 0, n);
                    acumulado.Append(chunk);

                    // Consumir todo lo procesable (mensajes completos o líneas sueltas como ACK)
                    while (true)
                    {
                        string texto = acumulado.ToString();

                        // 1) ¿Hay un paquete completo terminado en "Cambio"?
                        var m = RegexMensaje.Match(texto);
                        if (m.Success)
                        {
                            string bloque = m.Groups[1].Value; // "---- usuario ----\n...\n-----------------\n"
                            EscribirSeguro("\n" + bloque);     // Mostrar el bloque “tal cual”
                            int consumir = m.Index + m.Length;
                            acumulado.Remove(0, consumir);
                            continue; // seguir procesando lo que quede
                        }

                        // 2) Si no hay paquete, ¿hay al menos una línea completa? (para ACK u otros avisos)
                        int nl = texto.IndexOf('\n');
                        if (nl >= 0)
                        {
                            string linea = texto.Substring(0, nl);
                            if (linea.EndsWith("\r")) linea = linea.Substring(0, linea.Length - 1);

                            if (!string.IsNullOrEmpty(linea))
                            {
                                if (linea.Equals("RECIBIDO", StringComparison.OrdinalIgnoreCase))
                                    EscribirSeguro("[SERVIDOR] RECIBIDO");
                                else
                                    EscribirSeguro("[SERVIDOR] " + linea);
                            }

                            acumulado.Remove(0, nl + 1);
                            continue;
                        }

                        // No hay nada completo para consumir todavía
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                EscribirSeguro("[CLIENTE] Lector finalizado: " + ex.Message);
            }
        });
    }

    static void EnviarLinea(Socket s, string linea)
    {
        var datos = Encoding.UTF8.GetBytes(linea + "\n");
        s.Send(datos);
    }

    static string? LeerLinea(Socket s)
    {
        var bytes = new byte[1];
        var acumulado = new List<byte>(64);
        while (true)
        {
            int n = s.Receive(bytes, 0, 1, SocketFlags.None);
            if (n == 0) return null;
            if (bytes[0] == (byte)'\n') break;
            acumulado.Add(bytes[0]);
        }
        if (acumulado.Count > 0 && acumulado[acumulado.Count - 1] == (byte)'\r')
            acumulado.RemoveAt(acumulado.Count - 1);
        return Encoding.UTF8.GetString(acumulado.ToArray());
    }
}
