using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;

class Cliente
{
    const int PUERTO = 1234;
    const string PALABRA_ENVIO = "Cambio";
    const string PALABRA_FIN = "Fuera";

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
            Console.WriteLine($"[CLIENTE] Conectado a {ipServidor}:{PUERTO}");

            // —— Handshake de usuario con reintentos si está ocupado ——
            while (true)
            {
                Console.Write("Nombre de usuario: ");
                var candidato = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(candidato)) continue;

                EnviarLinea(socket, "USER " + candidato.Trim());
                string? resp = LeerLinea(socket);
                if (resp == null)
                {
                    Console.WriteLine("[CLIENTE] Servidor cerró durante el handshake.");
                    return;
                }

                if (resp.Equals("OK", StringComparison.OrdinalIgnoreCase))
                {
                    usuario = candidato.Trim();
                    Console.WriteLine($"[CLIENTE] Usuario aceptado: {usuario}");
                    break;
                }
                else if (resp.Equals("TAKEN", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("[CLIENTE] Ese nombre ya está en uso. Probá con otro.");
                }
                else if (resp.Equals("INVALID", StringComparison.OrdinalIgnoreCase) ||
                         resp.Equals("EXPECT USER", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("[CLIENTE] Nombre inválido. Intentá de nuevo.");
                }
                else
                {
                    Console.WriteLine($"[CLIENTE] Respuesta inesperada del servidor: {resp}. Intentá de nuevo.");
                }
            }

            Console.WriteLine("\nEscribí tu mensaje en varias líneas.");
            Console.WriteLine($"Para ENVIAR, escribí '{PALABRA_ENVIO}' en una línea sola.");
            Console.WriteLine($"Si el cuerpo termina con '{PALABRA_FIN}', se cierra la conexión.\n");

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

                    // Leer ACK (opcional)
                    try
                    {
                        socket.ReceiveTimeout = 5000; // 5 s para ACK
                        byte[] buf = new byte[256];
                        int n = socket.Receive(buf);
                        if (n > 0)
                        {
                            string ack = Encoding.UTF8.GetString(buf, 0, n);
                            Console.WriteLine($"[SERVIDOR] {ack.TrimEnd()}");
                        }
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                    {
                        Console.WriteLine("[SERVIDOR] (sin ACK en 5 s)");
                    }

                    if (cuerpo.TrimEnd().EndsWith(PALABRA_FIN, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("[CLIENTE] Fin solicitado (Fuera).");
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
            Console.WriteLine($"[CLIENTE] Error: {ex.Message}");
        }
        finally
        {
            try { socket.Shutdown(SocketShutdown.Both); } catch { }
            try { socket.Close(); } catch { }
            Console.WriteLine("[CLIENTE] Conexión cerrada.");
        }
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
