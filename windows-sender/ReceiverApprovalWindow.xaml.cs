using System.Windows;
using System.Windows.Input;

namespace ShareCameraAudioSender;

public partial class ReceiverApprovalWindow : Window
{
    public ReceiverApprovalWindow(string receiverName, string fingerprint, bool identityChanged)
    {
        InitializeComponent();

        HeadingText.Text = identityChanged
            ? "Cambió la identidad de la Mac"
            : "¿Confiar en esta Mac?";
        ExplanationText.Text = identityChanged
            ? "La identidad de esta Mac es distinta a la guardada anteriormente. Si no esperabas este cambio, rechaza la conexión."
            : "Confirma que este es el receptor con el que quieres compartir cámara y micrófono. Al confiar, las próximas conexiones serán automáticas.";
        ReceiverNameText.Text = receiverName;
        FingerprintText.Text = fingerprint;
    }

    private void Approve_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Reject_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
