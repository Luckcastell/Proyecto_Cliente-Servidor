using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

class Servidor
{
    const int PUERTO = 1234;
    const string PALABRA_ENVIO = "Cambio";
    const string PALABRA_FIN = "Fuera";

    // Usuarios conectados en este momento (unicidad, case-insensitive)
    static readonly object candadoUsuarios = new object();
    static readonly HashSet<string> UsuariosActivos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    static readonly object candadoConsola = new object();
    static void EscribirSeguro(string texto)
    {
        lock (candadoConsola) Console.WriteLine(texto);
    }

    // Detecta mensajes que terminan con una línea "Cambio"
    static readonly Regex RegexMensaje = new Regex(@"(?ms)(.+?)\r?\nCambio\r?\n");

    static void Main(string[] args)
    {
        IPAddress ip = IPAddress.Parse("127.0.0.1");
        var escuchador = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        try
        {
            escuchador.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            escuchador.Bind(new IPEndPoint(ip, PUERTO));
            escuchador.Listen(50);

            EscribirSeguro($"[SERVIDOR] Escuchando en {ip}:{PUERTO}");

            while (true)
            {
                var conexion = escuchador.Accept();
                EscribirSeguro($"[SERVIDOR] Conectado: {conexion.RemoteEndPoint}");
                _ = Task.Run(() => AtenderCliente(conexion));
            }
        }
        catch (Exception ex)
        {
            EscribirSeguro($"[SERVIDOR] Error en escuchador: {ex.Message}");
        }
    }

    static void AtenderCliente(Socket conexion)
    {
        string ep = SafeEndPoint(conexion);
        string? usuario = null;

        try
        {
            // —— Handshake de usuario: USER <nombre>\n ——
            while (true)
            {
                string? linea = LeerLinea(conexion);
                if (linea == null)
                {
                    EscribirSeguro($"[SERVIDOR] {ep} desconectado durante handshake.");
                    return;
                }

                if (linea.StartsWith("USER ", StringComparison.Ordinal))
                {
                    string candidato = linea.Substring(5).Trim();
                    if (string.IsNullOrWhiteSpace(candidato))
                    {
                        EnviarLinea(conexion, "INVALID"); // vacío o inválido
                        continue;
                    }

                    bool tomado;
                    lock (candadoUsuarios)
                    {
                        tomado = UsuariosActivos.Contains(candidato);
                        if (!tomado) UsuariosActivos.Add(candidato);
                    }

                    if (tomado)
                    {
                        EnviarLinea(conexion, "TAKEN"); // nombre en uso
                        continue;
                    }

                    usuario = candidato;
                    EnviarLinea(conexion, "OK");
                    EscribirSeguro($"[SERVIDOR] Usuario '{usuario}' autenticado desde {ep}");
                    break; // handshake listo
                }
                else
                {
                    EnviarLinea(conexion, "EXPECT USER");
                }
            }

            // —— Bucle de mensajes (protocolo "radio") ——
            byte[] bufferBytes = new byte[4096];
            var acumulado = new StringBuilder();

            while (true)
            {
                int recibidos = conexion.Receive(bufferBytes);
                if (recibidos == 0) break; // cliente cerró

                string bloque = Encoding.UTF8.GetString(bufferBytes, 0, recibidos);
                acumulado.Append(bloque);

                // Procesar todos los mensajes completos que hayan llegado
                while (true)
                {
                    string texto = acumulado.ToString();
                    var m = RegexMensaje.Match(texto);
                    if (!m.Success) break;

                    string mensajeConSeparadores = m.Groups[1].Value; // incluye "---- {usuario} ----" y "-----------------"
                    EscribirSeguro(mensajeConSeparadores);

                    // Extraer cuerpo para evaluar si termina en "Fuera"
                    string cuerpo = ExtraerCuerpo(mensajeConSeparadores, out string? usuarioCabecera);
                    bool cerrar = cuerpo.TrimEnd().EndsWith(PALABRA_FIN, StringComparison.OrdinalIgnoreCase);

                    // Enviar ACK
                    EnviarAck(conexion, "RECIBIDO\n");

                    // Consumir lo ya procesado (mensaje + "Cambio\n")
                    int consumirHasta = m.Index + m.Length;
                    acumulado.Remove(0, consumirHasta);

                    if (cerrar)
                    {
                        EscribirSeguro($"[SERVIDOR] {ep} ({usuarioCabecera ?? usuario}) solicitó cerrar (Fuera).");
                        return; // finally cierra socket y libera usuario
                    }
                }
            }
        }
        catch (Exception ex)
        {
            EscribirSeguro($"[SERVIDOR] {ep} error: {ex.Message}");
        }
        finally
        {
            // liberar nombre de usuario si estaba registrado
            if (!string.IsNullOrEmpty(usuario))
            {
                lock (candadoUsuarios) UsuariosActivos.Remove(usuario);
            }
            try { conexion.Shutdown(SocketShutdown.Both); } catch { }
            try { conexion.Close(); } catch { }
            EscribirSeguro($"[SERVIDOR] {ep} desconectado.");
        }
    }

    static void EnviarAck(Socket conexion, string texto)
    {
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(texto);
            conexion.Send(bytes);
        }
        catch { /* si no se puede enviar, seguimos igual */ }
    }

    static void EnviarLinea(Socket s, string linea)
    {
        var datos = Encoding.UTF8.GetBytes(linea + "\n");
        s.Send(datos);
    }

    // Lee hasta '\n' (quita '\r' final si existe). Devuelve null si el cliente cierra.
    static string? LeerLinea(Socket s)
    {
        var bytes = new List<byte>(64);
        var buf = new byte[1];
        while (true)
        {
            int n = s.Receive(buf, 0, 1, SocketFlags.None);
            if (n == 0) return null; // cerró
            if (buf[0] == (byte)'\n') break;
            bytes.Add(buf[0]);
        }
        if (bytes.Count > 0 && bytes[bytes.Count - 1] == (byte)'\r') bytes.RemoveAt(bytes.Count - 1);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    // Acepta cabecera "---- {usuario} ----"
    static string ExtraerCuerpo(string mensaje, out string? usuarioCabecera)
    {
        var m = Regex.Match(mensaje, @"(?s)^\s*---- (?<usuario>.+) ----\r?\n(?<cuerpo>.*)\r?\n-----------------\s*$");
        if (m.Success)
        {
            usuarioCabecera = m.Groups["usuario"].Value;
            return m.Groups["cuerpo"].Value;
        }
        usuarioCabecera = null;
        return mensaje;
    }

    static string SafeEndPoint(Socket s)
    {
        try { return s.RemoteEndPoint?.ToString() ?? "(desconocido)"; }
        catch { return "(desconocido)"; }
    }
}
